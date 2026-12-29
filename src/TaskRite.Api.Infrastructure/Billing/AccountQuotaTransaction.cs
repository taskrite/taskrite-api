using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

// All admission/count/write operations must use this same open SQL transaction.
public static class AccountQuotaTransaction
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    public static async Task LockAsync(DbConnection connection, DbTransaction transaction, int accountId, CancellationToken cancellationToken)
    {
        if (!await transaction.LockAsync($"TaskRite:AccountQuota:{accountId}", LockTimeout, cancellationToken))
            throw new AccountQuotaExceededException("Account admission is busy. Retry the request.");
    }

    public static async Task EnsureAsync(DbConnection connection, DbTransaction transaction, int accountId, string metric, CancellationToken cancellationToken)
    {
        var plan = await FindLimitAsync(connection, transaction, accountId, metric, cancellationToken);
        if (plan == null || !plan.IsEnabled)
            throw new AccountQuotaExceededException("Active account quota configuration is required.");
        if (!plan.LimitValue.HasValue)
            return;
        var sql = metric switch
        {
            "MaxUsers" => "SELECT COUNT(DISTINCT UserId) FROM dbo.AccountUsers WHERE AccountId=@accountId AND IsDeleted=0",
            "MaxProducts" => "SELECT COUNT(*) FROM dbo.Products WHERE AccountId=@accountId AND Deleted_At IS NULL",
            "MaxDepartments" => "SELECT COUNT(*) FROM dbo.Departments d JOIN dbo.Products p ON p.ID=d.Product_ID WHERE p.AccountId=@accountId AND p.Deleted_At IS NULL AND d.Is_Deleted=0",
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
        var used = await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { accountId }, transaction, cancellationToken: cancellationToken));
        if (used >= plan.LimitValue.Value)
            throw new AccountQuotaExceededException($"Account {metric} limit reached.");
    }

    public static async Task<int> ProductAccountAsync(DbConnection connection, DbTransaction transaction, int productId, CancellationToken ct)
    {
        var account = await connection.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT AccountId FROM dbo.Products WHERE ID=@productId AND Deleted_At IS NULL", new { productId }, transaction, cancellationToken: ct));
        if (account is not > 0)
            throw new AccountQuotaExceededException("Product account quota configuration is required.");
        await LockAsync(connection, transaction, account.Value, ct);
        // Bind the resource to the same account after waiting for the admission lock.
        var current = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($"SELECT AccountId FROM dbo.Products{connection.Dialect().Hint("HOLDLOCK")}WHERE ID=@productId AND Deleted_At IS NULL{connection.Dialect().ForShare()}", new { productId }, transaction, cancellationToken: ct));
        if (current != account)
            throw new AccountQuotaExceededException("Product account changed. Retry the request.");
        return account.Value;
    }

    public static async Task EnsureStorageAsync(DbConnection connection, DbTransaction transaction, int accountId, long incomingBytes, CancellationToken ct)
    {
        if (incomingBytes <= 0)
            throw new AccountQuotaExceededException("Invalid upload size.");
        var plan = await FindLimitAsync(connection, transaction, accountId, "StorageMb", ct);
        if (plan == null || !plan.IsEnabled)
            throw new AccountQuotaExceededException("Active account storage quota configuration is required.");
        var fileLimit = await FindLimitAsync(connection, transaction, accountId, "MaxUploadFileMb", ct);
        if (fileLimit != null && (!fileLimit.IsEnabled || (fileLimit.LimitValue.HasValue && incomingBytes > (long)fileLimit.LimitValue.Value * 1048576)))
            throw new AccountQuotaExceededException("Upload file limit reached.");
        if (!plan.LimitValue.HasValue)
            return;
        var used = await connection.ExecuteScalarAsync<long>(new CommandDefinition($"""
            SELECT COALESCE(SUM(CAST(f.File_Size AS bigint)),0) FROM dbo.CDN_Files f JOIN dbo.Products p ON p.ID=f.Product_ID
            WHERE p.AccountId=@accountId AND {StorageUsageSql.CountedFilePredicate(connection.Dialect())}
            """, new { accountId }, transaction, cancellationToken: ct));
        if (incomingBytes > (long)plan.LimitValue.Value * 1048576 - used)
            throw new AccountQuotaExceededException("Account storage limit reached.");
    }

    public static async Task AdmitMemberAsync(DbConnection connection, DbTransaction transaction, int accountId, int userId, CancellationToken cancellationToken)
    {
        // Caller already holds the account admission lock. Existing members consume no second seat.
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.AccountUsers WHERE AccountId=@accountId AND UserId=@userId AND IsDeleted=0", new { accountId, userId }, transaction, cancellationToken: cancellationToken)) > 0)
            return;
        await EnsureAsync(connection, transaction, accountId, "MaxUsers", cancellationToken);
        var restored = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.AccountUsers SET IsDeleted=0,Role='member' WHERE AccountId=@accountId AND UserId=@userId",
            new { accountId, userId }, transaction, cancellationToken: cancellationToken));
        if (restored == 0)
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO dbo.AccountUsers(AccountId,UserId,Role) VALUES(@accountId,@userId,'member')",
                new { accountId, userId }, transaction, cancellationToken: cancellationToken));
    }

    // The plan is read without a lock on PostgreSQL: a plan change meanwhile counts as made after this admission.
    private static Task<LimitRow?> FindLimitAsync(DbConnection connection, DbTransaction transaction, int accountId, string metric, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        return connection.QueryFirstOrDefaultAsync<LimitRow>(new CommandDefinition($"""
            SELECT {d.Top("1")} pf.LimitValue,pf.IsEnabled FROM dbo.Subscriptions s JOIN dbo.PlanFeatures pf ON pf.PlanId=s.PlanId
            WHERE s.AccountId=@accountId AND s.Status IN ('active','trialing') AND pf.FeatureKey=@metric ORDER BY s.Id DESC {d.Limit("1")}
            """, new { accountId, metric }, transaction, cancellationToken: cancellationToken));
    }

    private sealed class LimitRow { public int? LimitValue { get; set; } public bool IsEnabled { get; set; } }
}
