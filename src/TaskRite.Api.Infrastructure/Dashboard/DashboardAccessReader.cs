using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Departments;

namespace TaskRite.Api.Infrastructure.Dashboard;

/// <summary>Resolves what one user may see on the dashboard of one product.</summary>
internal static class DashboardAccessReader
{
    internal static async Task<DashboardAccessSnapshot> ReadAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken)
    {
        if (!await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken))
            return new();
        var taskRead = await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken);
        var actor = await ReadActorAsync(connection, productId, userId, cancellationToken);
        var departments = await ReadDepartmentsAsync(connection, productId, userId, cancellationToken);
        var managedDepartmentIds = await ReadManagedDepartmentIdsAsync(connection, productId, userId, cancellationToken);
        return new()
        {
            ProductAccessible = true,
            TaskRead = taskRead,
            TeamRead = actor.Manager,
            ClockworkRead = actor.ClockworkRead,
            Position = actor.Position,
            Departments = departments,
            ManagedDepartmentIds = managedDepartmentIds
        };
    }

    private static Task<ActorRow> ReadActorAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken) =>
        connection.QuerySingleAsync<ActorRow>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId THEN 1 ELSE 0 END AS bit) AS Manager,
                   COALESCE(pr.""key"",pu.Role,'') AS Position,
                   CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Product_Users cw WHERE cw.Product_ID=@ProductId AND cw.User_ID=@UserId AND cw.IS_DELETED=0) THEN 1 ELSE 0 END AS bit) AS ClockworkRead
            FROM dbo.Products p
            LEFT JOIN dbo.Product_Users pu ON pu.ID=(SELECT MIN(first.ID) FROM dbo.Product_Users first WHERE first.Product_ID=p.ID AND first.User_ID=@UserId
                         AND ISNULL(first.IS_DELETED,0)=0 AND ISNULL(first.Status,1)=1)
            LEFT JOIN dbo.ProductRoles pr ON pr.Id=pu.RoleId AND pr.IsActive=1 WHERE p.ID=@ProductId",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));

    private static async Task<DashboardDepartmentContextDto[]> ReadDepartmentsAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken)
    {
        var departments = await connection.QueryAsync<DashboardDepartmentContextDto>(new CommandDefinition(@"
            SELECT DISTINCT d.ID AS Id,d.Name,ISNULL(dc.Code,'GENERAL') AS CategoryCode,ISNULL(dc.Name,'General') AS CategoryName,
                   ISNULL(dc.Dashboard_Template_Key,'general') AS DashboardTemplateKey,CAST(ISNULL(du.Is_Primary,0) AS bit) AS IsPrimary
            FROM dbo.Department_Users du INNER JOIN dbo.Departments d ON d.ID=du.Department_ID
            LEFT JOIN dbo.Department_Categories dc ON dc.ID=d.Category_ID AND " + DepartmentCategoryScope.ReadablePredicate + @"
            WHERE d.Product_ID=@ProductId AND du.User_ID=@UserId AND du.Is_Deleted=0 AND d.Is_Deleted=0",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));
        return departments.OrderByDescending(d => d.IsPrimary).ThenBy(d => d.Id).ToArray();
    }

    private static async Task<int[]> ReadManagedDepartmentIdsAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken)
    {
        var ids = await connection.QueryAsync<int>(new CommandDefinition(@"SELECT DISTINCT du.Department_ID FROM dbo.Department_Users du
                INNER JOIN dbo.Departments d ON d.ID=du.Department_ID AND d.Product_ID=@ProductId AND d.Is_Deleted=0
                WHERE du.User_ID=@UserId AND du.Is_Deleted=0 AND LOWER(LTRIM(RTRIM(du.Role)))='manager'",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));
        return ids.ToArray();
    }

    private sealed class ActorRow
    {
        public bool Manager { get; set; }
        public bool ClockworkRead { get; set; }
        public string Position { get; set; } = "";
    }
}
