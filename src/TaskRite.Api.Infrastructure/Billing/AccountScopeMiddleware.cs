using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

public static class AccountScopeSelection
{
    public const string ItemKey = "TaskRite.BillingAccountId";
    public static int? Select(IReadOnlyCollection<int> memberships, int? requested)
        => requested.HasValue ? (memberships.Contains(requested.Value) ? requested : null)
            : memberships.Count == 1 ? memberships.Single() : null;
}

public sealed class AccountScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        var path = context.Request.Path;
        var creatingProduct = HttpMethods.IsPost(context.Request.Method)
            && path.Equals(new PathString("/api/products"), StringComparison.OrdinalIgnoreCase)
            && DeploymentSettings.IsSaaS(configuration);
        var scoped = path.StartsWithSegments("/api/billing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/checkout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/account-entitlements", StringComparison.OrdinalIgnoreCase) || creatingProduct;
        if (!scoped || path.Equals(new PathString("/api/billing/payment-callback")) || context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }
        // Shared Enterprise entitlements belong to the installation, whose account has no member list to check a header against.
        if (path.Equals(new PathString("/api/account-entitlements/current")) && !DeploymentSettings.IsSaaS(configuration))
        {
            await next(context);
            return;
        }
        var header = context.Request.Headers["X-TaskRite-Account-Id"].ToString();
        int? requested = null;
        if (!string.IsNullOrWhiteSpace(header))
        {
            if (!int.TryParse(header, out var id) || id <= 0)
            {
                context.Response.StatusCode = 400;
                return;
            }
            requested = id;
        }
        if (!int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.Response.StatusCode = 401;
            return;
        }
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        var memberships = (await connection.QueryAsync<int>(new CommandDefinition(
            "SELECT DISTINCT AccountId FROM dbo.AccountUsers WHERE UserId=@UserId AND IsDeleted=0",
            new { UserId = userId }, cancellationToken: context.RequestAborted))).ToArray();
        var selected = AccountScopeSelection.Select(memberships, requested);
        if (!selected.HasValue)
        {
            if (requested.HasValue)
                await RejectAsync(context, StatusCodes.Status403Forbidden, "Account access denied.");
            else
                await RejectAsync(context, StatusCodes.Status409Conflict, "Select an account before accessing billing.");
            return;
        }
        context.Items[AccountScopeSelection.ItemKey] = selected.Value;
        if (creatingProduct && !await CanCreateProductAsync(connection, selected.Value, userId, context.RequestAborted))
        {
            await RejectAsync(context, StatusCodes.Status403Forbidden, "Account product creation permission denied.");
            return;
        }
        // Billing and checkout are owner-only, regardless of global or product roles.
        var privateBilling = path.StartsWithSegments("/api/billing", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/checkout", StringComparison.OrdinalIgnoreCase);
        if (privateBilling && !await AccountBillingOwnership.CanManageAsync(connection, selected.Value, userId, context.RequestAborted))
        {
            await RejectAsync(context, StatusCodes.Status403Forbidden, "Only the workspace owner can access billing.");
            return;
        }
        await next(context);
    }

    private static Task<bool> CanCreateProductAsync(DbConnection connection, int accountId, int userId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.AccountUsers au JOIN dbo.Accounts a ON a.Id=au.AccountId
              WHERE au.AccountId=@AccountId AND au.UserId=@UserId AND au.IsDeleted=0
                AND au.Role IN ('owner','admin') AND a.Status='active') THEN 1 ELSE 0 END AS bit)
            """, new { AccountId = accountId, UserId = userId }, cancellationToken: cancellationToken));

    private static Task RejectAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new { message }, context.RequestAborted);
    }
}
