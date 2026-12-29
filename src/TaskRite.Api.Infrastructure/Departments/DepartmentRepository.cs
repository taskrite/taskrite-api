using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.Infrastructure.Departments;

/// <summary>Departments of a product. Members and categories have their own repositories.</summary>
public sealed class DepartmentRepository : IDepartmentRepository
{
    private const string IdentityColumns = @"
                    d.ID AS id,
                    d.Product_ID AS productId,
                    d.Name AS name,
                    ISNULL(d.Description, '') AS description,
                    NULLIF(LTRIM(RTRIM(ISNULL(d.Email, ''))), '') AS email,";

    private const string ListFilterSql = @"
            WHERE (@SearchPattern IS NULL OR name LIKE @SearchPattern ESCAPE '~' OR description LIKE @SearchPattern ESCAPE '~')
              AND (
                @Status IS NULL
                OR (LOWER(@Status) = 'active' AND userCount > 0)
                OR (LOWER(@Status) = 'inactive' AND userCount = 0)
              )";

    private readonly TaskRiteDatabase _database;
    private readonly bool _saas;

    public DepartmentRepository(IConfiguration configuration)
    {
        _saas = DeploymentSettings.IsSaaS(configuration);
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> IsProductManagerAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await IsProductManagerAsync(connection, productId, userId, cancellationToken);
    }

    /// <summary>The product's manager, as long as that user still has access to the product.</summary>
    internal static async Task<bool> IsProductManagerAsync(DbConnection connection, int productId, int userId, CancellationToken cancellationToken)
    {
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Products
            WHERE ID = @ProductId AND Manager_User_ID = @UserId AND Deleted_At IS NULL",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0 && await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<bool> IsDepartmentManagerAsync(int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Departments
            WHERE ID = @DepartmentId AND Created_By = @UserId",
            new { DepartmentId = departmentId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Products WHERE ID = @ProductId AND Deleted_At IS NULL",
            new { ProductId = productId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> DepartmentExistsAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Departments
            WHERE ID = @DepartmentId AND Product_ID = @ProductId AND Is_Deleted = 0",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<DepartmentListResult> ListAsync(
        int productId,
        int page,
        int pageSize,
        bool usePagination,
        string? search = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var searchPattern = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim().Replace("~", "~~")}%";
        var paginationSql = usePagination ? "OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY" : "";

        var departments = (await connection.QueryAsync<DepartmentDto>(new CommandDefinition(@"
            " + DepartmentBaseSql + @"
            SELECT id, productId, name, description, email, categoryId, categoryCode, categoryName, dashboardTemplateKey, sortOrder, createdAt, updatedAt, userCount
            FROM DepartmentBase
            " + ListFilterSql + @"
            ORDER BY CASE WHEN createdAt IS NULL THEN 1 ELSE 0 END, createdAt DESC, id DESC
            " + paginationSql,
            new { ProductId = productId, SearchPattern = searchPattern, Status = status, Offset = Math.Max(0, (page - 1) * pageSize), PageSize = pageSize },
            cancellationToken: cancellationToken))).ToList();

        var total = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            " + DepartmentBaseSql + @"
            SELECT COUNT(1)
            FROM DepartmentBase
            " + ListFilterSql,
            new { ProductId = productId, SearchPattern = searchPattern, Status = status },
            cancellationToken: cancellationToken));

        if (departments.Count > 0)
            await AddMemberPreviewsAsync(connection, productId, departments, usePagination, cancellationToken);

        return new DepartmentListResult
        {
            Items = departments,
            Total = total,
            Page = page,
            PageSize = usePagination ? pageSize : total
        };
    }

    private const string CategoryColumns = @"
                    dc.ID AS categoryId,
                    ISNULL(dc.Code, 'GENERAL') AS categoryCode,
                    ISNULL(dc.Name, 'General') AS categoryName,
                    ISNULL(dc.Dashboard_Template_Key, 'general') AS dashboardTemplateKey,";

    private const string CategoryJoin = @"
                LEFT JOIN dbo.Department_Categories dc ON dc.ID = d.Category_ID AND " + DepartmentCategoryScope.ReadablePredicate;

    private const string DepartmentBaseSql = @"
            WITH DepartmentBase AS
            (
                SELECT" + IdentityColumns + CategoryColumns + @"
                    d.Sort_Order AS sortOrder,
                    d.Created_Date AS createdAt,
                    d.Updated_Date AS updatedAt,
                    (SELECT COUNT(*) FROM dbo.Department_Users du WHERE du.Department_ID = d.ID AND " + DepartmentMembershipSql.CurrentMemberPredicate + @") AS userCount
                FROM dbo.Departments d" + CategoryJoin + @"
                WHERE d.Product_ID = @ProductId AND d.Is_Deleted = 0
            )";

    // One bounded batch for the authorized product, never a request/query per card.
    // Same identity fields and membership/deleted-user rules as DepartmentMemberRepository.GetUsersAsync.
    private static async Task AddMemberPreviewsAsync(DbConnection connection, int productId, IReadOnlyCollection<DepartmentDto> departments, bool usePagination, CancellationToken cancellationToken)
    {
        var pageScope = usePagination ? " AND d.ID IN @DepartmentIds" : "";
        var preview = await connection.QueryAsync<DepartmentUserRow>(new CommandDefinition(@"
                WITH Members AS (
                    SELECT du.Department_ID AS DepartmentId, du.User_ID AS UserId,
                           u.Username, up.Name, up.Surname, up.AvatarUrl, du.Role,
                           COUNT(*) OVER (PARTITION BY du.Department_ID) AS MemberCount,
                           ROW_NUMBER() OVER (PARTITION BY du.Department_ID ORDER BY
                               CASE WHEN LOWER(LTRIM(RTRIM(du.Role))) = 'manager' THEN 0 ELSE 1 END, du.ID) AS position
                    FROM dbo.Department_Users du
                    INNER JOIN dbo.Departments d ON d.ID = du.Department_ID
                    INNER JOIN dbo.Users u ON u.ID = du.User_ID
                    LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
                    WHERE d.Product_ID = @ProductId AND d.Is_Deleted = 0
                      AND " + DepartmentMembershipSql.CurrentMemberPredicate + " AND u.Is_Delete = 0" + pageScope + @"
                )
                SELECT DepartmentId, UserId, Username, Name, Surname, AvatarUrl, Role, MemberCount
                FROM Members WHERE position <= 5 ORDER BY DepartmentId, position",
            new { ProductId = productId, DepartmentIds = departments.Select(d => d.id).ToArray() },
            cancellationToken: cancellationToken));
        var membersByDepartment = preview.ToLookup(member => member.DepartmentId);
        foreach (var department in departments)
        {
            var members = membersByDepartment[department.id];
            // Display count follows the same live-user membership rules as GetUsersAsync.
            // Preserve legacy userCount for existing clients.
            department.memberCount = members.FirstOrDefault()?.MemberCount ?? 0;
            department.memberPreview = members.Select(member => new DepartmentMemberPreviewDto
            {
                departmentId = member.DepartmentId,
                userId = member.UserId,
                userName = member.GetDisplayName(),
                role = member.Role ?? "Member",
                avatarUrl = member.AvatarUrl
            }).ToArray();
        }
    }

    /// <summary>The department without its members.</summary>
    public async Task<DepartmentDetailDto?> GetDetailAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<DepartmentDetailDto>(new CommandDefinition(@"
                SELECT" + IdentityColumns + CategoryColumns + @"
                    d.Created_Date AS createdAt,
                    d.Updated_Date AS updatedAt
                FROM dbo.Departments d" + CategoryJoin + @"
                WHERE d.ID = @DepartmentId AND d.Product_ID = @ProductId AND d.Is_Deleted = 0",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));
    }

    public async Task<DepartmentAuditSnapshot?> GetAuditSnapshotAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<DepartmentAuditSnapshot>(new CommandDefinition(@"
            SELECT
                d.ID AS Id,
                d.Product_ID AS ProductId,
                d.Name,
                ISNULL(d.Description, '') AS Description,
                NULLIF(LTRIM(RTRIM(ISNULL(d.Email, ''))), '') AS Email,
                d.Created_By AS CreatedBy,
                " + UserDisplayNameSql.Expression + @" AS ManagerDisplayName,
                (SELECT COUNT(1) FROM dbo.Department_Users du WHERE du.Department_ID = d.ID AND " + DepartmentMembershipSql.CurrentMemberPredicate + @") AS MemberCount,
                d.Is_Deleted AS IsDeleted
            FROM dbo.Departments d
            LEFT JOIN dbo.Users u ON u.ID = d.Created_By
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE d.ID = @DepartmentId AND d.Product_ID = @ProductId",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CreateAsync(int productId, int userId, DepartmentRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (_saas)
        {
            var account = await AccountQuotaTransaction.ProductAccountAsync(connection, transaction, productId, cancellationToken);
            await AccountQuotaTransaction.EnsureAsync(connection, transaction, account, "MaxDepartments", cancellationToken);
        }
        var categoryId = await HoldCategoryAsync(connection, transaction, productId, request.CategoryId, cancellationToken);
        var createdId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Departments
                (Product_ID, Name, Category_ID, Description, Email, Sort_Order, Created_By, Created_Date, Updated_Date, Is_Deleted)
            VALUES (@ProductId, @Name, @CategoryId, @Description, @Email, @SortOrder, @CreatedBy, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, 0){connection.Dialect().ReturnIdentity("ID")}",
            new
            {
                ProductId = productId,
                Name = request.Name,
                CategoryId = categoryId,
                Description = request.Description ?? "",
                Email = NormalizeEmail(request.Email),
                SortOrder = request.SortOrder,
                CreatedBy = userId
            },
            transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return createdId;
    }

    /// <summary>
    /// The requested category, or the product's GENERAL category when there is one. It cannot be withdrawn until the
    /// transaction ends.
    /// </summary>
    private static async Task<int?> HoldCategoryAsync(DbConnection connection, DbTransaction transaction, int productId, int? requestedCategoryId, CancellationToken cancellationToken)
    {
        var dialect = connection.Dialect();
        var wanted = requestedCategoryId.HasValue ? "dc.ID = @CategoryId" : "dc.Code = 'GENERAL'";
        var categoryId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT {dialect.Top("1")} dc.ID
            FROM dbo.Department_Categories dc{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE {wanted} AND {DepartmentCategoryScope.ReadablePredicate}
            ORDER BY dc.Sort_Order ASC, dc.ID ASC{dialect.Limit("1")}{dialect.ForShare("dc")}",
            new { ProductId = productId, CategoryId = requestedCategoryId },
            transaction, cancellationToken: cancellationToken));
        if (requestedCategoryId.HasValue && categoryId == null)
            throw new DepartmentCategoryUnavailableException();
        return categoryId;
    }

    public async Task UpdateAsync(int departmentId, DepartmentRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Departments
            SET Name = @Name,
                Category_ID = @CategoryId,
                Description = @Description,
                Email = @Email,
                Sort_Order = @SortOrder,
                Updated_Date = {TurkeySqlTime.Now}
            WHERE ID = @DepartmentId AND Is_Deleted = 0
              AND (@CategoryId IS NULL OR EXISTS (
                SELECT 1 FROM dbo.Department_Categories dc
                WHERE dc.ID=@CategoryId AND " + DepartmentCategoryScope.ReadablePredicate.Replace("@ProductId", "Departments.Product_ID") + @"))",
            new { DepartmentId = departmentId, Name = request.Name, CategoryId = request.CategoryId, Description = request.Description ?? "", Email = NormalizeEmail(request.Email), SortOrder = request.SortOrder },
            cancellationToken: cancellationToken));
        if (affected == 0)
            throw new DepartmentCategoryUnavailableException();
    }

    public async Task DeleteAsync(int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Departments
            SET Is_Deleted = 1, Updated_Date = {TurkeySqlTime.Now}
            WHERE ID = @DepartmentId",
            new { DepartmentId = departmentId },
            cancellationToken: cancellationToken));
    }

    private static string? NormalizeEmail(string? email) => string.IsNullOrWhiteSpace(email) ? null : email.Trim();
}
