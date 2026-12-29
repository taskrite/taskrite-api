using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

/// <summary>
/// Update requests that a manager sends to the owner of a task or ticket. Every write locks the work item first and then its
/// follow-ups, and cancels open requests whose recipient no longer owns the work.
/// </summary>
public sealed class DeliveryFollowupService(IConfiguration config, ICurrentUserService actor, IDeliveryFollowupOutbox? notificationOutbox = null)
{
    private const int MaxRequestsPerHour = 20;
    private const int MaxTextLength = 4000;
    private static readonly TimeSpan CreateLockTimeout = TimeSpan.FromSeconds(10);
    private const string RequestNotification = "delivery-followup-request";
    private const string ReminderNotification = "delivery-followup-reminder";

    // What each action of the API records as an event and changes on the follow-up.
    private static readonly IReadOnlyDictionary<string, FollowupChange> Changes = new Dictionary<string, FollowupChange>
    {
        ["answer"] = new("answered", "Status='answered',RespondedAt=TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00'),ResponseReferenceId=@eventId,ResponseText=@text"),
        ["cancel"] = new("cancelled", "Status='cancelled',CancellationReason='requester_cancelled'"),
        ["remind"] = new("reminder", "LastReminderAt=TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00')")
    };

    public static bool Configured(IConfiguration configuration)
        => configuration.GetValue<bool>("DeliveryControl:FollowUps:Enabled") && NotificationOutboxStore.Enabled(configuration);

    public static async Task<bool> AvailableAsync(IConfiguration config, DbConnection connection, DbTransaction? tx, CancellationToken ct)
        => Configured(config) && await connection.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DeliveryFollowups',N'U') IS NOT NULL
              AND OBJECT_ID(N'dbo.DeliveryFollowupEvents',N'U') IS NOT NULL
              AND COL_LENGTH(N'dbo.DeliveryFollowups',N'ResponseText') IS NOT NULL
              AND COL_LENGTH(N'dbo.DeliveryFollowupEvents',N'OperationId') IS NOT NULL
              {OpenRequestIndexExists(connection.Dialect())}
              AND OBJECT_ID(N'dbo.NotificationOutboxV1',N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit)
            """, transaction: tx, cancellationToken: ct));

    // SQL Server only: the index can be disabled there, and then nothing keeps two open requests for one work item apart.
    private static string OpenRequestIndexExists(SqlDialect dialect) => dialect.Provider == DatabaseProvider.SqlServer
        ? "AND EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.DeliveryFollowups') AND name=N'UX_DeliveryFollowups_Open' AND is_unique=1 AND is_disabled=0 AND has_filter=1)"
        : "";

    public async Task<IReadOnlyList<DeliveryFollowup>> ListAsync(int productId, string type, int workId, CancellationToken ct)
    {
        DeliveryFollowupRules.ValidateWork(type, workId);
        RequireAuthenticated();
        // Reading is not a notification: with the queue (or the feature) off there is simply nothing to follow up.
        // Writes still answer 503; the list answers an empty page so the work detail keeps loading.
        if (!ConfiguredForRead())
            return [];
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        if (!await AvailableAsync(config, connection, tx, ct))
            return [];
        if (!await DeliveryFollowupAccess.CanReadWorkAsync(connection, tx, productId, type, workId, actor.UserId, ct))
            throw new DeliveryFollowupException(404, "work_not_found");
        await LockWorkAsync(connection, tx, productId, type, workId, ct);
        var d = connection.Dialect();
        var rows = (await connection.QueryAsync<DeliveryFollowup>(new CommandDefinition($"""
            SELECT{d.Top("50")}* FROM dbo.DeliveryFollowups WHERE ProductId=@productId AND WorkType=@type AND WorkId=@workId
              AND (RequestedByUserId=@userId OR RequestedToUserId=@userId) ORDER BY CASE WHEN Status='awaitingResponse' THEN 0 ELSE 1 END,Id DESC{d.Limit("50")}
            """, new { productId, type, workId, userId = actor.UserId }, tx, cancellationToken: ct))).ToArray();
        await tx.CommitAsync(ct);
        return rows;
    }

    // Internal worker path: no caller-supplied identity, no read DTO is returned.
    // Revalidate recipients and requester permissions in bounded batches after reassignment/deletion/revocation.
    public async Task<int> ReconcileAsync(int after, CancellationToken ct)
    {
        if (!Configured(config))
            return 0;
        await using var connection = TaskRiteDatabase.From(config).CreateConnection();
        await connection.OpenAsync(ct);
        if (!await AvailableAsync(config, connection, null, ct))
            return 0;
        // Follow-ups of a deleted product are skipped, not cancelled, so restoring the product brings them back.
        var d = connection.Dialect();
        var rows = (await connection.QueryAsync<DeliveryFollowup>(new CommandDefinition($"""
            SELECT{d.Top("50")}f.* FROM dbo.DeliveryFollowups f{d.Hint("READCOMMITTED")}
            JOIN dbo.Products p{d.Hint("READCOMMITTED")} ON p.ID=f.ProductId AND p.Deleted_At IS NULL
            WHERE f.Id>@after AND f.Status='awaitingResponse' ORDER BY f.Id{d.Limit("50")}
            """, new { after }, cancellationToken: ct))).ToArray();
        // One transaction each: the rows come in the order of the follow-ups, while others lock several tasks in the order of the tasks.
        foreach (var row in rows)
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            await LockWorkAsync(connection, tx, row.ProductId, row.WorkType, row.WorkId, ct);
            if (!await RequesterStillAllowedAsync(connection, tx, row, ct))
                await CancelAfterRequesterLostAccessAsync(connection, tx, row, ct);
            await tx.CommitAsync(ct);
        }
        return rows.LastOrDefault()?.Id ?? 0;
    }

    public async Task<DeliveryFollowup> CreateAsync(int productId, CreateDeliveryFollowup request, CancellationToken ct)
    {
        DeliveryFollowupRules.ValidateIdentity(request.WorkType, request.WorkId, request.OperationId);
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        await RequireAvailableAsync(connection, tx, ct);
        if (!await DeliveryFollowupAccess.CanManageAsync(connection, tx, productId, actor.UserId, ct)
            || !await DeliveryFollowupAccess.CanReadWorkAsync(connection, tx, productId, request.WorkType, request.WorkId, actor.UserId, ct))
            throw new DeliveryFollowupException(403, "delivery_access_denied");
        // One request at a time per requester: a repeated operation and the hourly limit are decided on rows that may not exist yet.
        if (!await tx.LockAsync($"TaskRite:DeliveryFollowups:{productId}:{actor.UserId}", CreateLockTimeout, ct))
            throw new DeliveryFollowupException(503, "followups_unavailable");
        var d = connection.Dialect();
        var owner = await LockWorkAsync(connection, tx, productId, request.WorkType, request.WorkId, ct);

        var prior = await connection.QuerySingleOrDefaultAsync<DeliveryFollowup>(new CommandDefinition(
            $"SELECT * FROM dbo.DeliveryFollowups{d.Hint("UPDLOCK,HOLDLOCK")} WHERE ProductId=@productId AND RequestedByUserId=@userId AND OperationId=@OperationId{d.ForUpdate()}",
            new { productId, userId = actor.UserId, request.OperationId }, tx, cancellationToken: ct));
        if (prior is not null)
        {
            // A repeated request gets the first answer again.
            if (prior.WorkType != request.WorkType || prior.WorkId != request.WorkId)
                throw new DeliveryFollowupException(409, "operation_identity_conflict");
            await tx.CommitAsync(ct);
            return prior;
        }
        if (owner is null || owner == actor.UserId)
        {
            // Commit first: LockWorkAsync may have cancelled requests to an earlier owner.
            await tx.CommitAsync(ct);
            throw new DeliveryFollowupException(409, "recipient_unavailable");
        }
        await RequireNoPendingRequestAsync(connection, tx, productId, request, owner.Value, ct);
        await RequireBelowHourlyLimitAsync(connection, tx, productId, ct);

        var row = await connection.QuerySingleAsync<DeliveryFollowup>(new CommandDefinition($"""
            INSERT INTO dbo.DeliveryFollowups(ProductId,WorkType,WorkId,RequestedByUserId,RequestedToUserId,OperationId,RequestedAt,Status)
            {d.Output("inserted.*")}VALUES(@productId,@WorkType,@WorkId,@userId,@owner,@OperationId,TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00'),'awaitingResponse'){d.Returning("*")}
            """, new { productId, request.WorkType, request.WorkId, request.OperationId, userId = actor.UserId, owner }, tx, cancellationToken: ct));
        await AddEventAsync(connection, tx, row.Id, request.OperationId, "requested", null, ct);
        await NotifyRecipientAsync(connection, tx, row, RequestNotification, request.OperationId, ct);
        await tx.CommitAsync(ct);
        return row;
    }

    public async Task<DeliveryFollowup> ActAsync(int productId, int id, string action, DeliveryFollowupAction request, CancellationToken ct)
    {
        if (id <= 0 || request.OperationId == Guid.Empty || !Changes.TryGetValue(action, out var change) || (request.Text?.Length ?? 0) > MaxTextLength
            || action == "answer" && string.IsNullOrWhiteSpace(request.Text))
            throw new DeliveryFollowupException(400, "invalid_followup_action");
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginLockingTransactionAsync(ct);
        await RequireAvailableAsync(connection, tx, ct);
        var scope = await AuthorizeActionAsync(connection, tx, productId, id, action, ct);
        await LockWorkAsync(connection, tx, productId, scope.WorkType, scope.WorkId, ct);

        var d = connection.Dialect();
        var row = await connection.QuerySingleAsync<DeliveryFollowup>(new CommandDefinition(
            $"SELECT * FROM dbo.DeliveryFollowups{d.Hint("UPDLOCK,HOLDLOCK")} WHERE Id=@id AND ProductId=@productId{d.ForUpdate()}",
            new { id, productId }, tx, cancellationToken: ct));
        var text = request.Text?.Trim();
        var prior = await connection.QuerySingleOrDefaultAsync<ActionEvent>(new CommandDefinition(
            "SELECT ActorUserId,Kind,Text FROM dbo.DeliveryFollowupEvents WHERE FollowupId=@id AND OperationId=@OperationId",
            new { id, request.OperationId }, tx, cancellationToken: ct));
        if (prior is not null)
        {
            // A repeated action gets the current state again.
            if (prior.ActorUserId != actor.UserId || prior.Kind != change.EventKind || prior.Text != text)
                throw new DeliveryFollowupException(409, "operation_identity_conflict");
            await tx.CommitAsync(ct);
            return row;
        }
        if (row.Status == "cancelled" && row.CancellationReason == "work_or_recipient_changed")
        {
            // Commit first: LockWorkAsync may just have cancelled this request.
            await tx.CommitAsync(ct);
            throw new DeliveryFollowupException(409, "work_or_recipient_changed");
        }
        DeliveryFollowupRules.RequirePending(row);
        if (action == "remind")
            await RequireReminderAllowedAsync(connection, tx, row, ct);

        var eventId = await AddEventAsync(connection, tx, id, request.OperationId, change.EventKind, text, ct);
        row = await connection.QuerySingleAsync<DeliveryFollowup>(new CommandDefinition(
            $"UPDATE dbo.DeliveryFollowups SET {change.Assignments}{d.Output("inserted.*")}WHERE Id=@id AND ProductId=@productId{d.Returning("*")}",
            new { id, productId, eventId, text }, tx, cancellationToken: ct));
        if (action == "remind")
            await NotifyRecipientAsync(connection, tx, row, ReminderNotification, request.OperationId, ct);
        await tx.CommitAsync(ct);
        return row;
    }

    private void RequireAuthenticated()
    {
        if (!actor.IsAuthenticated || actor.UserId <= 0)
            throw new DeliveryFollowupException(401, "unauthenticated");
    }

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        RequireAuthenticated();
        if (!Configured(config))
            throw new DeliveryFollowupException(503, "followups_unavailable");
        var connection = TaskRiteDatabase.From(config).CreateConnection();
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private bool ConfiguredForRead()
    {
        try
        {
            return Configured(config);
        }
        catch (NotificationOutboxUnavailableException)
        {
            return false;
        }
    }

    private async Task RequireAvailableAsync(DbConnection connection, DbTransaction tx, CancellationToken ct)
    {
        if (!await AvailableAsync(config, connection, tx, ct))
            throw new DeliveryFollowupException(503, "followups_unavailable");
    }

    /// <summary>Locks the work item and returns its owner, or null when nobody can answer for it.</summary>
    private static async Task<int?> LockWorkAsync(DbConnection connection, DbTransaction tx, int productId, string type, int workId, CancellationToken ct)
    {
        var owner = await DeliveryFollowupAccess.OwnerAsync(connection, tx, productId, type, workId, ct);
        if (owner.HasValue
            && (!await DeliveryFollowupAccess.IsActiveUserAsync(connection, tx, owner.Value, ct)
                || !await DeliveryFollowupAccess.CanReadWorkAsync(connection, tx, productId, type, workId, owner.Value, ct)))
            owner = null;
        await CancelRequestsToOthersAsync(connection, tx, productId, type, workId, owner, ct);
        return owner;
    }

    // Called with the work row locked, before accessing lifecycle rows. Never expose an old recipient's request.
    private static Task CancelRequestsToOthersAsync(DbConnection connection, DbTransaction tx, int productId, string type, int workId, int? owner, CancellationToken ct)
        => CancelAsync(connection, tx, "work_or_recipient_changed",
            "ProductId=@productId AND WorkType=@type AND WorkId=@workId AND (CAST(@owner AS int) IS NULL OR RequestedToUserId<>@owner)",
            new { productId, type, workId, owner }, ct);

    private static Task CancelAfterRequesterLostAccessAsync(DbConnection connection, DbTransaction tx, DeliveryFollowup row, CancellationToken ct)
        => CancelAsync(connection, tx, "requester_access_changed", "Id=@Id AND ProductId=@ProductId", new { row.Id, row.ProductId }, ct);

    private static async Task CancelAsync(DbConnection connection, DbTransaction tx, string reason, string condition, object parameters, CancellationToken ct)
    {
        var d = connection.Dialect();
        var cancelled = await connection.QueryAsync<int>(new CommandDefinition($"""
            UPDATE dbo.DeliveryFollowups SET Status='cancelled',CancellationReason='{reason}'{d.Output("inserted.Id")}
            WHERE Status='awaitingResponse' AND {condition}{d.Returning("Id")}
            """, parameters, tx, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DeliveryFollowupEvents(FollowupId,OperationId,ActorUserId,CreatedAt,Kind)
            VALUES(@Id,NEWID(),0,TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00'),'invalidated')
            """, cancelled.Select(id => new { Id = id }), tx, cancellationToken: ct));
    }

    private static async Task<bool> RequesterStillAllowedAsync(DbConnection connection, DbTransaction tx, DeliveryFollowup row, CancellationToken ct)
        => await DeliveryFollowupAccess.IsActiveUserAsync(connection, tx, row.RequestedByUserId, ct)
            && await DeliveryFollowupAccess.CanManageAsync(connection, tx, row.ProductId, row.RequestedByUserId, ct)
            && await DeliveryFollowupAccess.CanReadWorkAsync(connection, tx, row.ProductId, row.WorkType, row.WorkId, row.RequestedByUserId, ct);

    private static async Task RequireNoPendingRequestAsync(DbConnection connection, DbTransaction tx, int productId, CreateDeliveryFollowup request, int owner, CancellationToken ct)
    {
        // The locked work item keeps other requesters away while there is no row yet.
        var d = connection.Dialect();
        var pending = await connection.QuerySingleOrDefaultAsync<DeliveryFollowup>(new CommandDefinition($"""
            SELECT * FROM dbo.DeliveryFollowups{d.Hint("UPDLOCK,HOLDLOCK")} WHERE ProductId=@productId AND WorkType=@WorkType AND WorkId=@WorkId AND RequestedToUserId=@owner AND Status='awaitingResponse'{d.ForUpdate()}
            """, new { productId, request.WorkType, request.WorkId, owner }, tx, cancellationToken: ct));
        if (pending is not null)
            throw new DeliveryFollowupException(409, "update_already_requested");
    }

    private async Task RequireBelowHourlyLimitAsync(DbConnection connection, DbTransaction tx, int productId, CancellationToken ct)
    {
        var d = connection.Dialect();
        var recent = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM dbo.DeliveryFollowups{d.Hint("UPDLOCK,HOLDLOCK")} WHERE ProductId=@productId AND RequestedByUserId=@userId AND RequestedAt>{d.DateAdd("hour", "-1", "SYSDATETIMEOFFSET()")}",
            new { productId, userId = actor.UserId }, tx, cancellationToken: ct));
        if (recent >= MaxRequestsPerHour)
            throw new DeliveryFollowupException(429, "followup_rate_limit");
    }

    /// <summary>Reads the follow-up without locking it and checks that the actor may take this action on it.</summary>
    private async Task<DeliveryFollowup> AuthorizeActionAsync(DbConnection connection, DbTransaction tx, int productId, int id, string action, CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<DeliveryFollowup>(new CommandDefinition(
            $"SELECT * FROM dbo.DeliveryFollowups{connection.Dialect().Hint("READCOMMITTED")} WHERE Id=@id AND ProductId=@productId AND (RequestedByUserId=@userId OR RequestedToUserId=@userId)",
            new { id, productId, userId = actor.UserId }, tx, cancellationToken: ct))
            ?? throw new DeliveryFollowupException(404, "followup_not_found");
        DeliveryFollowupRules.Authorize(row, actor.UserId, action);
        if (!await DeliveryFollowupAccess.CanReadWorkAsync(connection, tx, productId, row.WorkType, row.WorkId, actor.UserId, ct))
            throw new DeliveryFollowupException(404, "followup_not_found");
        if (action != "answer" && !await DeliveryFollowupAccess.CanManageAsync(connection, tx, productId, actor.UserId, ct))
            throw new DeliveryFollowupException(403, "delivery_access_denied");
        return row;
    }

    private static async Task RequireReminderAllowedAsync(DbConnection connection, DbTransaction tx, DeliveryFollowup row, CancellationToken ct)
    {
        var remindersLastDay = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM dbo.DeliveryFollowupEvents WHERE FollowupId=@id AND Kind='reminder' AND CreatedAt>{connection.Dialect().DateAdd("day", "-1", "SYSDATETIMEOFFSET()")}",
            new { id = row.Id }, tx, cancellationToken: ct));
        DeliveryFollowupRules.RequireReminder(row, DateTimeOffset.UtcNow, remindersLastDay);
    }

    private Task<int> AddEventAsync(DbConnection connection, DbTransaction tx, int id, Guid operation, string kind, string? text, CancellationToken ct)
        => connection.ExecuteScalarAsync<int>(new CommandDefinition($"""
            INSERT INTO dbo.DeliveryFollowupEvents(FollowupId,OperationId,ActorUserId,Kind,CreatedAt,Text)
            VALUES(@id,@operation,@user,@kind,TODATETIMEOFFSET(SYSUTCDATETIME(),'+00:00'),@text){connection.Dialect().ReturnIdentity()}
            """, new { id, operation, user = actor.UserId, kind, text }, tx, cancellationToken: ct));

    private async Task NotifyRecipientAsync(DbConnection connection, DbTransaction tx, DeliveryFollowup row, string kind, Guid operation, CancellationToken ct)
    {
        if (notificationOutbox is not null)
        {
            await notificationOutbox.AppendAsync(connection, tx, row, kind, operation, ct);
            return;
        }
        var accountId = await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT AccountId FROM dbo.Products WHERE ID=@ProductId", row, tx, cancellationToken: ct));
        await NotificationOutboxStore.AppendAsync(connection, tx, new(accountId, row.ProductId, kind, row.Id, operation.ToString("N")), new CreateNotificationMessage
        {
            UserIds = [row.RequestedToUserId],
            Icon = "delivery-followup",
            Title = kind == RequestNotification ? "Progress update requested" : "Progress update reminder",
            Content = "Please respond to the update request on the assigned work item.",
            Category = "notification",
            ActionUrl = DeliveryFollowupAccess.ActionUrl(row.ProductId, row.WorkType, row.WorkId)
        }, ct);
    }

    private sealed record FollowupChange(string EventKind, string Assignments);

    private sealed class ActionEvent
    {
        public int ActorUserId { get; set; }
        public string Kind { get; set; } = "";
        public string? Text { get; set; }
    }
}
