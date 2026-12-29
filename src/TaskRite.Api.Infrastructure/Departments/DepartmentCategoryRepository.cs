using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Departments;

public sealed class DepartmentCategoryRepository : IDepartmentCategoryRepository
{
    private readonly TaskRiteDatabase _database;

    public DepartmentCategoryRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> DepartmentCategoryExistsAsync(int productId, int categoryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Department_Categories dc
            WHERE dc.ID = @CategoryId AND " + DepartmentCategoryScope.ReadablePredicate,
            new { ProductId = productId, CategoryId = categoryId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<IReadOnlyCollection<DepartmentCategoryDto>> GetCategoriesAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var rows = await connection.QueryAsync<DepartmentCategoryDto>(new CommandDefinition(@"
            SELECT
                ID AS id,
                Product_ID AS productId,
                Code AS code,
                Name AS name,
                ISNULL(Description, '') AS description,
                Dashboard_Template_Key AS dashboardTemplateKey,
                Is_System AS isSystem,
                Is_Active AS isActive
            FROM dbo.Department_Categories dc
            WHERE " + DepartmentCategoryScope.ReadablePredicate + @"
            ORDER BY Is_System DESC, Sort_Order ASC, Name ASC",
            new { ProductId = productId }, cancellationToken: cancellationToken));
        return rows.ToList();
    }

    public async Task<int> CreateCategoryAsync(int productId, int userId, DepartmentCategoryRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        if (!await DepartmentRepository.IsProductManagerAsync(connection, productId, userId, cancellationToken))
            throw new UnauthorizedAccessException("Product management access denied.");
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Parallel inserts of one code could otherwise end as a deadlock on SQL Server.
        if (!await transaction.LockAsync($"TaskRite:DepartmentCategories:{productId}", TimeSpan.FromSeconds(10), cancellationToken))
            throw new TimeoutException("The department categories are busy.");
        // A built-in code is refused: dashboard layouts are stored per product and category code.
        try
        {
            var id = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            INSERT INTO dbo.Department_Categories
                (Product_ID, Code, Name, Description, Dashboard_Template_Key, Is_System, Is_Active, Sort_Order, Created_By, Updated_By, Created_At, Updated_At)
            SELECT @ProductId, @Code, @Name, @Description, @DashboardTemplateKey, 0, 1, 100, @UserId, @UserId, SYSUTCDATETIME(), SYSUTCDATETIME()
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.Department_Categories
                WHERE Code = @Code AND Product_ID IS NULL AND Is_System = 1 AND Created_By IS NULL AND Is_Active = 1){connection.Dialect().ReturnIdentity("ID")}",
                new
                {
                    ProductId = productId,
                    Code = NormalizeCategoryCode(request.Code, request.Name),
                    Name = request.Name?.Trim(),
                    Description = request.Description ?? "",
                    DashboardTemplateKey = string.IsNullOrWhiteSpace(request.DashboardTemplateKey) ? "general" : request.DashboardTemplateKey.Trim(),
                    UserId = userId
                },
                transaction, cancellationToken: cancellationToken)) ?? throw new DepartmentCategoryUnavailableException();
            await transaction.CommitAsync(cancellationToken);
            return id;
        }
        catch (DbException ex) when (ex.IsUniqueViolation()) // unique index or key violation
        {
            throw new DepartmentCategoryUnavailableException();
        }
    }

    private static string NormalizeCategoryCode(string? code, string? name)
    {
        var source = string.IsNullOrWhiteSpace(code) ? name ?? "" : code;
        var chars = source.Trim().ToUpperInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
        var normalized = new string(chars);
        while (normalized.Contains("__", StringComparison.Ordinal))
            normalized = normalized.Replace("__", "_", StringComparison.Ordinal);
        normalized = normalized.Trim('_');
        return string.IsNullOrWhiteSpace(normalized) ? "CUSTOM" : normalized;
    }
}
