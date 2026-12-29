using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>The assignee as a client sent it: a principal id, a user id (older clients), or only a name.</summary>
internal sealed record AssigneeSelection(int? PrincipalId, int? UserId, string? Name)
{
    public bool IsSet => PrincipalId.HasValue || UserId.HasValue || !string.IsNullOrWhiteSpace(Name);
}

/// <summary>A checked assignee. <see cref="Principal"/> is null when the task is left unassigned.</summary>
internal sealed record TaskAssignee(int? PrincipalId, AssigneePrincipal? Principal)
{
    public string DisplayName => Principal?.DisplayName ?? string.Empty;

    /// <summary>Value of the older Tasks.AssigneeId column, which can only point to a user.</summary>
    public int? LegacyUserId => Principal is { IsUser: true } ? Principal.UserId : null;
}

internal sealed class AssigneePrincipal
{
    public int ID { get; set; }
    public string PrincipalType { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public int? UserId { get; set; }

    public bool IsUser => string.Equals(PrincipalType, "USER", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Turns the assignee of a request into a principal that may be assigned to tasks of the product.</summary>
internal static class TaskAssigneeResolver
{
    /// <returns>The assignee, or a Validation error that the caller must answer after rolling back.</returns>
    public static async Task<OperationResult<TaskAssignee>> ResolveAsync(
        DbConnection connection, DbTransaction transaction, int productId, AssigneeSelection selection)
    {
        var principalId = await ResolveAssigneePrincipalIdAsync(connection, selection.PrincipalId, selection.UserId, transaction);
        if (selection.IsSet && !await IsPrincipalAssignableToProductAsync(connection, productId, principalId, transaction))
        {
            return InvalidSelection();
        }

        return await LoadAssigneeAsync(connection, transaction, selection, principalId);
    }

    /// <summary>Like <see cref="ResolveAsync"/>, but tries the user id when the principal id cannot be assigned.</summary>
    public static async Task<OperationResult<TaskAssignee>> ResolveWithUserFallbackAsync(
        DbConnection connection, DbTransaction transaction, int productId, AssigneeSelection selection)
    {
        var principalId = await ResolveAssigneePrincipalIdAsync(connection, selection.PrincipalId, selection.UserId, transaction);
        if (selection.IsSet && !await IsPrincipalAssignableToProductAsync(connection, productId, principalId, transaction))
        {
            var fallbackPrincipalId = await ResolveAssigneePrincipalIdAsync(connection, null, selection.UserId, transaction);
            if (fallbackPrincipalId == principalId ||
                !await IsPrincipalAssignableToProductAsync(connection, productId, fallbackPrincipalId, transaction))
            {
                return InvalidSelection();
            }

            principalId = fallbackPrincipalId;
        }

        return await LoadAssigneeAsync(connection, transaction, selection, principalId);
    }

    private static OperationResult<TaskAssignee> InvalidSelection() =>
        OperationResult<TaskAssignee>.Validation("Invalid assignee selection");

    private static async Task<OperationResult<TaskAssignee>> LoadAssigneeAsync(
        DbConnection connection, DbTransaction transaction, AssigneeSelection selection, int? principalId)
    {
        var principal = await GetPrincipalAsync(connection, principalId, transaction);
        return selection.IsSet && principal == null
            ? OperationResult<TaskAssignee>.Validation("Assignee information not found")
            : OperationResult<TaskAssignee>.Success(new TaskAssignee(principalId, principal));
    }

    private static async Task<int?> ResolveAssigneePrincipalIdAsync(
        DbConnection connection, int? assigneePrincipalId, int? legacyAssigneeId, DbTransaction transaction)
    {
        if (assigneePrincipalId.HasValue)
        {
            return assigneePrincipalId.Value;
        }

        if (!legacyAssigneeId.HasValue)
        {
            return null;
        }

        var d = connection.Dialect();
        return await connection.QueryFirstOrDefaultAsync<int?>($@"
            SELECT{d.Top("1")}ID
            FROM Principals
            WHERE User_ID = @UserId{d.Limit("1")}",
            new { UserId = legacyAssigneeId.Value },
            transaction);
    }

    private static async Task<AssigneePrincipal?> GetPrincipalAsync(
        DbConnection connection, int? principalId, DbTransaction transaction)
    {
        if (!principalId.HasValue)
        {
            return null;
        }

        return await connection.QueryFirstOrDefaultAsync<AssigneePrincipal>(@"
            SELECT
                p.ID,
                p.Principal_Type AS PrincipalType,
                p.Display_Name AS DisplayName,
                p.User_ID AS UserId
            FROM Principals p
            WHERE p.ID = @Id",
            new { Id = principalId.Value },
            transaction);
    }

    /// <summary>Only an active user who is an active product member with a role other than "Other" can be assigned.</summary>
    private static async Task<bool> IsPrincipalAssignableToProductAsync(
        DbConnection connection, int productId, int? principalId, DbTransaction transaction)
    {
        var principal = await GetPrincipalAsync(connection, principalId, transaction);
        if (principal is not { IsUser: true })
        {
            return false;
        }

        // The membership this decision rests on stays until the task is saved.
        if (principal.UserId is { } assigneeUserId)
            await AccessRowLocks.HoldAsync(transaction, productId, assigneeUserId);
        var membershipCount = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM Product_Users pu
            INNER JOIN Users u
                ON u.ID = pu.User_ID
            WHERE pu.Product_ID = @ProductId
              AND pu.User_ID = @UserId
              AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
              AND u.Is_Delete = 0
              AND u.Is_Active = 1
              AND UPPER(LTRIM(RTRIM(ISNULL(pu.Role, '')))) <> 'OTHER'",
            new { ProductId = productId, UserId = principal.UserId },
            transaction);

        return membershipCount > 0;
    }
}
