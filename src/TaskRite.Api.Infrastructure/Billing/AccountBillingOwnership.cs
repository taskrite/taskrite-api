using System.Data.Common;
using Dapper;
namespace TaskRite.Api.Infrastructure.Billing;

public static class AccountBillingOwnership
{
    public static Task<bool> CanManageAsync(DbConnection connection, int accountId, int userId, CancellationToken ct = default)
    {
        if (accountId <= 0 || userId <= 0)
            return Task.FromResult(false);
        // Actual account ownership is authoritative; an assigned admin/owner role is insufficient.
        return connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Accounts a JOIN dbo.AccountUsers au ON au.AccountId=a.Id
                WHERE a.Id=@AccountId AND a.OwnerUserId=@UserId AND a.Status='active'
                  AND au.UserId=@UserId AND au.IsDeleted=0
            ) THEN 1 ELSE 0 END AS bit)", new { AccountId = accountId, UserId = userId }, cancellationToken: ct));
    }
}
