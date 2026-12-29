using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

internal static class RefreshTokenStorageSchema
{
    // Fail closed on missing metadata/definition visibility, even when the trigger name is correct.
    internal static bool IsExpectedTriggerDefinition(string? definition) =>
        definition is not null && string.Equals(definition.Replace("\r\n", "\n"),
            RefreshTokenStorageContract.TriggerDefinition.Replace("\r\n", "\n"), StringComparison.Ordinal);

    internal static void RequireSnapshot(int version, string? activeKeyId, bool requireHmacWrites,
        bool metadataReady, string? triggerDefinition, DateTime? legacyDeadline, RefreshTokenFingerprintPolicy policy)
    {
        if (version != RefreshTokenStorageContract.Version || activeKeyId != policy.ActiveKeyId ||
            !requireHmacWrites || !metadataReady || !IsExpectedTriggerDefinition(triggerDefinition))
            throw new InvalidOperationException("Refresh token storage schema is not ready.");
        if (policy.LegacyReadEnabled
            ? legacyDeadline is null || DateTime.SpecifyKind(legacyDeadline.Value, DateTimeKind.Utc) != policy.LegacyReadUntilUtc!.Value.UtcDateTime
            : legacyDeadline is not null)
            throw new InvalidOperationException("Refresh token transition policy does not match.");
    }

    internal static async Task<bool> RequireAsync(DbConnection c, DbTransaction? tx,
        RefreshTokenFingerprintPolicy policy, bool legacyLookup, CancellationToken ct)
    {
        if (!policy.UseHmac)
            return true;
        // The policy table and its trigger are applied by hand and exist for SQL Server only. Fail closed without them.
        if (c.Dialect().Provider == DatabaseProvider.PostgreSql)
            throw new InvalidOperationException("Refresh token storage policy is unavailable on PostgreSQL. Use Auth:RefreshTokens:Mode=Preparation.");
        // SQL Server only: reads the system catalog.
        var row = await c.QuerySingleOrDefaultAsync<PolicyRow>(new CommandDefinition($"""
            {RefreshTokenStorageContract.MetadataBatch}
            SELECT ContractVersion,ActiveKeyId,LegacyReadUntilUtc,RequireHmacWrites,
              SYSUTCDATETIME() DatabaseUtcNow,
              (SELECT definition FROM sys.sql_modules
               WHERE object_id=OBJECT_ID(N'dbo.TR_RefreshTokens_RequireHmac',N'TR')) TriggerDefinition,
              @MetadataReady MetadataReady
            FROM dbo.RefreshTokenStoragePolicy WHERE Id=1
            """, transaction: tx, cancellationToken: ct));
        if (row is null)
            throw new InvalidOperationException("Refresh token storage policy is unavailable.");
        RequireSnapshot(row.ContractVersion, row.ActiveKeyId, row.RequireHmacWrites, row.MetadataReady,
            row.TriggerDefinition, row.LegacyReadUntilUtc, policy);
        return !legacyLookup || policy.LegacyReadsAllowed && row.LegacyReadUntilUtc > row.DatabaseUtcNow;
    }

    private sealed class PolicyRow
    {
        public int ContractVersion { get; set; }
        public string? ActiveKeyId { get; set; }
        public DateTime? LegacyReadUntilUtc { get; set; }
        public DateTime DatabaseUtcNow { get; set; }
        public bool MetadataReady { get; set; }
        public bool RequireHmacWrites { get; set; }
        public string? TriggerDefinition { get; set; }
    }
}
