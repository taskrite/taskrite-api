using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

public sealed class ProductCardSummaryService(IConfiguration configuration, ICurrentUserService currentUser)
{
    private const int MaxProductsPerRequest = 100;

    // Any one of these makes a product's GitLab connections visible to a member.
    private static readonly string[] GitLabViewKeys =
    [
        GitLabPermissionKeys.RepositoryView, GitLabPermissionKeys.IntegrationManage, GitLabPermissionKeys.PermissionsManage
    ];

    public async Task<OperationResult<ProductCardSummaryResult>> ReadAsync(ProductCardSummaryRequest request, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId <= 0)
            return OperationResult<ProductCardSummaryResult>.Unauthorized();
        if (request.AccountId <= 0 || request.ProductIds is null || request.ProductIds.Length > MaxProductsPerRequest || request.ProductIds.Any(id => id <= 0))
            return OperationResult<ProductCardSummaryResult>.Validation("A workspace and at most 100 positive product IDs are required.");
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        await connection.OpenAsync(ct);
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Accounts a
                WHERE a.Id=@AccountId AND a.Status='active' AND " + InstallationAccount.MemberPredicate("a.Id") + @") THEN 1 ELSE 0 END AS bit)",
            new { request.AccountId, UserId = currentUser.UserId }, cancellationToken: ct)))
            return OperationResult<ProductCardSummaryResult>.Forbidden();
        if (request.ProductIds.Length == 0)
            return OperationResult<ProductCardSummaryResult>.Success(new(request.AccountId, []));
        using var grid = await connection.QueryMultipleAsync(new CommandDefinition(Sql,
            new { request.AccountId, UserId = currentUser.UserId, ProductIds = request.ProductIds.Distinct().ToArray() }, cancellationToken: ct));
        var products = (await grid.ReadAsync<ProductRow>()).ToArray();
        var configs = (await grid.ReadAsync<ConfigRow>()).ToArray();
        var states = (await grid.ReadAsync<StateRow>()).ToArray();
        return OperationResult<ProductCardSummaryResult>.Success(new(request.AccountId, Compose(products, configs, states)));
    }

    // Every query checks the access itself instead of trusting what an earlier one has read.
    private static readonly string Scope = @"
        WITH Scope AS (
        SELECT p.ID AS Id,CASE WHEN p.Manager_User_ID=@UserId THEN 1 ELSE 0 END AS IsManager,
            CASE WHEN p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId THEN 1 ELSE 0 END AS IsAdmin,
            CASE WHEN " + ProductMembershipAccess.EligibleMemberPredicate + @" THEN 1 ELSE 0 END AS CanReadGitlab
        FROM Products p WHERE p.ID IN @ProductIds AND p.AccountId=@AccountId AND p.Deleted_At IS NULL
            AND (p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId OR " + ProductMembershipAccess.EligibleMemberPredicate + @")
            AND EXISTS(SELECT 1 FROM Accounts a
                WHERE a.Id=p.AccountId AND a.Status='active' AND " + InstallationAccount.MemberPredicate("a.Id") + "))";

    public static readonly string Sql = Scope + @"
        SELECT s.Id,CAST(s.IsManager AS bit) AS IsManager,CAST(s.IsAdmin AS bit) AS IsAdmin,CAST(s.CanReadGitlab AS bit) AS CanReadGitlab,
            CASE WHEN s.IsManager=1 THEN (SELECT COUNT(1) FROM Product_Invitations i JOIN ProductRoles r ON r.Id=i.RoleId WHERE i.Product_ID=s.Id AND (i.Status=0 OR i.Status IS NULL)) ELSE 0 END AS PendingInvitations
        FROM Scope s;" + Scope + @"
        SELECT g.Id,g.ProductId,g.ProjectName,g.ProjectId
        FROM Product_Git_Integrations g JOIN Scope s ON s.Id=g.ProductId
        WHERE s.CanReadGitlab=1 AND g.Provider='gitlab' AND g.IsActive=1 ORDER BY g.Id DESC;" + Scope + @"
        SELECT u.Product_ID AS ProductId,u.GitLab_Config_ID AS ConfigId,u.Permission_Key AS PermissionKey,u.Permission_State AS State
        FROM GitLab_User_Permissions u JOIN Scope s ON s.Id=u.Product_ID
        WHERE s.CanReadGitlab=1 AND u.User_ID=@UserId AND u.Permission_Key IN ('gitlab.repository.view','gitlab.integration.manage','gitlab.permissions.manage');";

    public static IReadOnlyList<ProductCardSummary> Compose(IEnumerable<ProductRow> products, IEnumerable<ConfigRow> configs, IEnumerable<StateRow> states)
    {
        var configLookup = configs.ToLookup(config => config.ProductId);
        var permissionLookup = states.ToLookup(state => state.ProductId);
        return products.Select(product => Summarize(product, configLookup[product.Id], permissionLookup[product.Id].ToArray())).ToArray();
    }

    private static ProductCardSummary Summarize(ProductRow product, IEnumerable<ConfigRow> configs, StateRow[] permissions)
    {
        var pendingInvitations = product.IsManager ? product.PendingInvitations : 0;
        // Corrupt duplicate permission rows must not turn an ambiguous allow/deny into a grant.
        if (!product.CanReadGitlab || HasDuplicates(permissions))
            return new ProductCardSummary(product.Id, pendingInvitations, product.IsManager, 0, 0, false, []);

        var visible = configs.Where(config => product.IsAdmin || CanViewConnection(config.Id, permissions)).ToArray();
        var projectNames = visible
            .Select(config => string.IsNullOrEmpty(config.ProjectName) ? config.ProjectId : config.ProjectName)
            .Where(name => !string.IsNullOrEmpty(name))
            .ToArray();
        return new ProductCardSummary(product.Id, pendingInvitations, product.IsManager, visible.Length, visible.Length, true, projectNames);
    }

    private static bool HasDuplicates(StateRow[] permissions)
        => permissions.GroupBy(state => $"{state.ConfigId}:{state.PermissionKey.ToLowerInvariant()}").Any(group => group.Count() > 1);

    private static bool CanViewConnection(int configId, StateRow[] permissions)
    {
        return GitLabViewKeys.Any(key => GitLabPermissionService.ResolvePermission(key, configId, FindState(null, key), FindState(configId, key)).Allowed);

        string? FindState(int? scope, string key)
            => permissions.FirstOrDefault(state => state.ConfigId == scope && string.Equals(state.PermissionKey, key, StringComparison.OrdinalIgnoreCase))?.State;
    }

    public sealed class ProductRow
    {
        public int Id { get; set; }
        public bool IsManager { get; set; }
        public bool IsAdmin { get; set; }
        public bool CanReadGitlab { get; set; } = true;
        public int PendingInvitations { get; set; }
    }

    public sealed class ConfigRow
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string ProjectName { get; set; } = "";
        public string ProjectId { get; set; } = "";
    }

    public sealed class StateRow
    {
        public int ProductId { get; set; }
        public int? ConfigId { get; set; }
        public string PermissionKey { get; set; } = "";
        public string State { get; set; } = "";
    }
}
