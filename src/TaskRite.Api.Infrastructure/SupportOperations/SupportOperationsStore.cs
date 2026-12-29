using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Application.SupportOperations.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using static TaskRite.Api.Infrastructure.SupportOperations.SupportOperationsDatabase;

namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>
/// Data access for support notification preferences, SLA escalation policies and SLA events.
/// Every method re-checks the caller's scope inside the same transaction it reads or writes in.
/// </summary>
public sealed class SupportOperationsStore(SupportOperationsDatabase database)
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(15);

    public async Task<SupportNotificationPreference[]> GetPreferencesAsync(int userId, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        var saved = (await connection.QueryAsync<SupportNotificationPreference>(Command(
                "SELECT EventType, Enabled FROM dbo.SupportNotificationPreferences WHERE UserId = @userId",
                new { userId }, ct)))
            .ToDictionary(preference => preference.EventType);

        return SupportOperationsPolicy.Events
            .Select(eventType => saved.GetValueOrDefault(eventType) ?? new SupportNotificationPreference(eventType, true))
            .ToArray();
    }

    public async Task SetPreferencesAsync(int userId, SupportNotificationPreference[] input, CancellationToken ct)
    {
        if (!SupportOperationsPolicy.AreCompletePreferences(input))
            throw new SupportOperationException(400, "invalid_preferences");

        await using var connection = await database.OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        await LockAsync(tx, "TaskRite:SupportNotificationPreferences:" + userId, ct);
        await connection.ExecuteAsync(Command("DELETE FROM dbo.SupportNotificationPreferences WHERE UserId = @userId", new { userId }, ct, tx));
        foreach (var preference in input)
        {
            await connection.ExecuteAsync(Command(
                "INSERT INTO dbo.SupportNotificationPreferences(UserId, EventType, Enabled) VALUES(@userId, @EventType, @Enabled)",
                new { userId, preference.EventType, preference.Enabled }, ct, tx));
        }
        await tx.CommitAsync(ct);
    }

    public async Task<long> SetPolicyAsync(int productId, int userId, SupportEscalationPolicy input, CancellationToken ct)
    {
        if (!SupportOperationsPolicy.IsValidEscalationPolicy(input))
            throw new SupportOperationException(400, "invalid_sla_policy");

        await using var connection = await database.OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        await RequireManagerAsync(connection, tx, productId, userId, ct);

        // Configured recipients are candidates, never grants. Current ticket ACL still filters each delivery.
        foreach (var recipient in input.RecipientUserIds)
        {
            var isMember = await connection.ExecuteScalarAsync<bool>(Command(
                "SELECT CAST(CASE WHEN " + SupportOperationsAuthorization.Member + " THEN 1 ELSE 0 END AS bit)",
                new { ProductId = productId, UserId = recipient }, ct, tx));
            if (!isMember)
                throw new SupportOperationException(400, "recipient_scope_unavailable");
        }

        // The first policy of a product has no row to lock yet.
        await LockAsync(tx, "TaskRite:SupportEscalationPolicy:" + productId, ct);
        var dialect = connection.Dialect();
        var current = await connection.ExecuteScalarAsync<long?>(Command(
            $"SELECT Version FROM dbo.SupportEscalationPolicies{dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE ProductId = @productId{dialect.ForUpdate()}",
            new { productId }, ct, tx));
        if ((current ?? 0) != input.Version)
            throw new SupportOperationException(409, "policy_version_conflict");

        var nextVersion = input.Version + 1;
        await connection.ExecuteAsync(Command(current.HasValue
            ? """
            UPDATE dbo.SupportEscalationPolicies
            SET Enabled = @Enabled, WarningMinutes = @WarningMinutes, EscalationMinutes = @EscalationMinutes, NotifyAssignee = @NotifyAssignee,
                RecipientUserIds = @recipients, MandatorySla = @MandatorySla, Version = @nextVersion
            WHERE ProductId = @productId
            """
            : """
            INSERT INTO dbo.SupportEscalationPolicies(ProductId, Enabled, WarningMinutes, EscalationMinutes, NotifyAssignee, RecipientUserIds, MandatorySla, Version)
            VALUES(@productId, @Enabled, @WarningMinutes, @EscalationMinutes, @NotifyAssignee, @recipients, @MandatorySla, @nextVersion)
            """,
            new
            {
                productId,
                input.Enabled,
                input.WarningMinutes,
                input.EscalationMinutes,
                input.NotifyAssignee,
                recipients = JsonSerializer.Serialize(input.RecipientUserIds.Distinct()),
                input.MandatorySla,
                nextVersion,
            }, ct, tx));
        await tx.CommitAsync(ct);
        return nextVersion;
    }

    public async Task<SupportEscalationPolicy> GetPolicyAsync(int productId, int userId, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        await RequireManagerAsync(connection, tx, productId, userId, ct);

        var row = await connection.QuerySingleOrDefaultAsync<PolicyRow>(Command(
            "SELECT Enabled, WarningMinutes, EscalationMinutes, NotifyAssignee, RecipientUserIds, MandatorySla, Version FROM dbo.SupportEscalationPolicies WHERE ProductId = @productId",
            new { productId }, ct, tx));
        var policy = row is null
            ? new SupportEscalationPolicy(false, null, null, true, [], true, 0)
            : new SupportEscalationPolicy(
                row.Enabled,
                row.WarningMinutes,
                row.EscalationMinutes,
                row.NotifyAssignee,
                JsonSerializer.Deserialize<int[]>(row.RecipientUserIds) ?? [],
                row.MandatorySla,
                row.Version);
        await tx.CommitAsync(ct);
        return policy;
    }

    public async Task<List<SupportSlaEvent>> GetSlaEventsAsync(int productId, int ticketId, int userId, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        if (!await SupportOperationsAuthorization.CanRead(connection, tx, productId, ticketId, userId, ct))
            throw new SupportOperationException(403, "support_scope_unavailable");

        var dialect = connection.Dialect();
        var events = (await connection.QueryAsync<SupportSlaEvent>(Command(
            $"SELECT {dialect.Top("20")} Target, Deadline, EventType, CreatedAt FROM dbo.SupportEscalationEvents WHERE TicketId = @ticketId ORDER BY CreatedAt DESC{dialect.Limit("20")}",
            new { ticketId }, ct, tx))).AsList();
        await tx.CommitAsync(ct);
        return events;
    }

    private static async Task RequireManagerAsync(DbConnection connection, DbTransaction tx, int productId, int userId, CancellationToken ct)
    {
        await AccessRowLocks.HoldAsync(tx, productId, userId, ct);
        var isManager = await connection.ExecuteScalarAsync<bool>(Command(
            "SELECT CAST(CASE WHEN " + SupportOperationsAuthorization.Manager + " THEN 1 ELSE 0 END AS bit)",
            new { ProductId = productId, UserId = userId }, ct, tx));
        if (!isManager)
            throw new SupportOperationException(403, "support_policy_permission_required");
    }

    private static async Task LockAsync(DbTransaction tx, string resource, CancellationToken ct)
    {
        if (!await tx.LockAsync(resource, LockTimeout, ct))
            throw new TimeoutException($"The lock {resource} is still taken.");
    }

    private sealed class PolicyRow
    {
        public bool Enabled { get; set; }
        public int? WarningMinutes { get; set; }
        public int? EscalationMinutes { get; set; }
        public bool NotifyAssignee { get; set; }
        public string RecipientUserIds { get; set; } = "[]";
        public bool MandatorySla { get; set; }
        public long Version { get; set; }
    }
}
