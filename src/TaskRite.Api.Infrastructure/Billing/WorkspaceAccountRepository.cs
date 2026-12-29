using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;
namespace TaskRite.Api.Infrastructure.Billing;

// Self service grants one lifetime owned SaaS company. Invited memberships are never counted.
// Historical ownership is counted to prevent deletion/recreation from multiplying Free quotas.
public sealed class WorkspaceAccountRepository(IConfiguration configuration) : IWorkspaceAccountRepository
{
    private bool SaaS => DeploymentSettings.IsSaaS(configuration);
    private DbConnection Connection() => TaskRiteDatabase.From(configuration).CreateConnection();
    public async Task<WorkspaceAccounts> GetAsync(int userId, CancellationToken ct = default)
    {
        if (!SaaS)
            return new([], false);
        await using var c = Connection();
        var accounts = (await c.QueryAsync<WorkspaceAccount>(new CommandDefinition("""
            SELECT a.Id,a.Name,au.Role,CAST(CASE WHEN a.OwnerUserId=@userId THEN 1 ELSE 0 END AS bit) AS IsOwner FROM dbo.AccountUsers au JOIN dbo.Accounts a ON a.Id=au.AccountId
            WHERE au.UserId=@userId AND au.IsDeleted=0 AND a.Status='active' ORDER BY a.Name,a.Id
            """, new { userId }, cancellationToken: ct))).ToArray();
        var owned = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.Accounts WHERE OwnerUserId=@userId AND DeploymentType='SaaS'", new { userId }, cancellationToken: ct));
        return new(accounts, owned == 0);
    }
    public async Task<OperationResult<WorkspaceAccount>> CreateAsync(int userId, string name, CancellationToken ct = default)
    {
        if (!SaaS)
            return OperationResult<WorkspaceAccount>.Forbidden("Company self service is available only in SaaS.");
        name = name.Trim();
        if (name.Length is < 2 or > 120)
            return OperationResult<WorkspaceAccount>.Validation("Company name must contain 2 to 120 characters.");
        await using var c = Connection();
        await c.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (!await tx.LockAsync($"TaskRite:CompanyBootstrap:{userId}", TimeSpan.FromSeconds(10), ct))
            return OperationResult<WorkspaceAccount>.Conflict("Company admission is busy. Retry.");
        if (!await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Users WHERE ID=@userId AND Is_Active=1 AND Is_Delete=0) THEN 1 ELSE 0 END AS bit)", new { userId }, tx, cancellationToken: ct)))
            return OperationResult<WorkspaceAccount>.Unauthorized();
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.Accounts WHERE OwnerUserId=@userId AND DeploymentType='SaaS'", new { userId }, tx, cancellationToken: ct)) > 0)
            return OperationResult<WorkspaceAccount>.Conflict("Self service supports one owned company per user. Existing memberships are preserved.");
        var plan = await c.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT Id FROM dbo.Plans WHERE Code='free'", transaction: tx, cancellationToken: ct));
        if (!plan.HasValue)
            return OperationResult<WorkspaceAccount>.Conflict("Free plan is not configured.");
        var id = await c.ExecuteScalarAsync<int>(new CommandDefinition($"""
            INSERT INTO dbo.Accounts(Name,Slug,OwnerUserId,DeploymentType,Status) VALUES(@name,@slug,@userId,'SaaS','active'){c.Dialect().ReturnIdentity()}
            """, new { name, slug = $"workspace-{Guid.NewGuid():N}", userId }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.AccountUsers(AccountId,UserId,Role) VALUES(@id,@userId,'owner');
            INSERT INTO dbo.Subscriptions(AccountId,PlanId,Status) VALUES(@id,@plan,'active');
            """, new { id, userId, plan }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return OperationResult<WorkspaceAccount>.Success(new(id, name, "owner", true));
    }
}
