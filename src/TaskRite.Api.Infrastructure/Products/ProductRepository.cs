using System.Data.Common;
using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

/// <summary>Product directory and product settings. Members and invitations have their own repositories.</summary>
public sealed class ProductRepository : IProductRepository
{
    private const int SlowQueryThresholdMs = 1000;

    private const string DirectoryFilterSql = @"p.Deleted_At IS NULL AND (
            p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId
            OR " + ProductMembershipAccess.EligibleMemberPredicate + @")
            AND (@AccountId IS NULL OR (p.AccountId=@AccountId AND EXISTS (
                SELECT 1 FROM dbo.AccountUsers scopedMember JOIN dbo.Accounts scopedAccount ON scopedAccount.Id=scopedMember.AccountId
                WHERE scopedMember.AccountId=@AccountId AND scopedMember.UserId=@UserId
                  AND scopedMember.IsDeleted=0 AND scopedAccount.Status='active'
            )))
            AND (
                @SearchPattern IS NULL
                OR p.Name LIKE @SearchPattern
                OR ISNULL(p.Description, '') LIKE @SearchPattern
                OR u.Username LIKE @SearchPattern
            )
            AND (
                @StatusFilter IS NULL
                OR (@StatusFilter = 'active' AND p.Status = 1)
                OR (@StatusFilter = 'inactive' AND p.Status = 0)
            )";

    private static string DirectorySql(SqlDialect d) => $@"
            SELECT
                p.ID AS id,
                p.Name AS name,
                ISNULL(p.Description, '') AS description,
                ISNULL(p.Manager_User_ID, 0) AS managerUserId,
                u.Username AS Manager_UserName,
                managerProfile.Name AS managerName,
                managerProfile.Surname AS managerSurname,
                managerProfile.AvatarUrl AS managerAvatarUrl,
                (SELECT COUNT(1) FROM dbo.Product_Users teamPu
                    WHERE teamPu.Product_ID = p.ID AND (teamPu.IS_DELETED = 0 OR teamPu.IS_DELETED IS NULL)) AS teamCount,
                p.Status AS Status,
                a.Id AS accountId,
                CAST(CASE WHEN a.OwnerUserId=@UserId AND a.Status='active' AND EXISTS (
                    SELECT 1 FROM dbo.AccountUsers ownerMember WHERE ownerMember.AccountId=a.Id AND ownerMember.UserId=@UserId AND ownerMember.IsDeleted=0
                ) THEN 1 ELSE 0 END AS bit) AS isAccountOwner,
                a.Name AS accountName,
                a.Slug AS accountSlug,
                a.Status AS accountStatus,
                a.DeploymentType AS deploymentType,
                CASE WHEN NULLIF(p.ProductImageUrl,'') IS NULL THEN NULL
                    WHEN @LegacyInlineLogos=1 AND p.ProductImageUrl LIKE 'data:image/%' THEN p.ProductImageUrl
                    ELSE CONCAT('/api/products/',p.ID,'/logo?revision=',{LogoRevision(d)}) END AS productImageUrl
            FROM dbo.Products p
            INNER JOIN dbo.Users u ON u.ID = p.Manager_User_ID
            LEFT JOIN dbo.User_Profiles managerProfile ON managerProfile.User_ID = p.Manager_User_ID
            LEFT JOIN dbo.Accounts a ON a.Id = p.AccountId
            WHERE " + DirectoryFilterSql + @"
            ORDER BY p.Name
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;

            SELECT COUNT(1)
            FROM dbo.Products p
            INNER JOIN dbo.Users u ON u.ID = p.Manager_User_ID
            WHERE " + DirectoryFilterSql + ";";

    /// <summary>The same revision as <see cref="PrivateImageData.LogoUrl"/>, so that a client can send the address back.</summary>
    private static string LogoRevision(SqlDialect d) => d.Provider == DatabaseProvider.PostgreSql
        // Stored logos are ASCII, whose UTF-16 form is every byte followed by a zero.
        ? @"upper(encode(sha256(decode(regexp_replace(encode(convert_to(p.ProductImageUrl,'UTF8'),'hex'),'(..)','\100','g'),'hex')),'hex'))"
        // SQL Server only: HASHBYTES.
        : "CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(nvarchar(max),p.ProductImageUrl)),2)";

    private readonly TaskRiteDatabase _database;
    private readonly ILogger<ProductRepository> _logger;
    private readonly bool _saas;
    private readonly ProductLogoStorage? _logos;

    public ProductRepository(IConfiguration configuration, ILogger<ProductRepository> logger, ProductLogoStorage? logos = null)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
        _logos = logos;
        _saas = DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<bool> HasAccountAccessAsync(int accountId, int userId, CancellationToken cancellationToken = default)
    {
        if (accountId <= 0 || userId <= 0)
            return false;
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.AccountUsers au JOIN dbo.Accounts a ON a.Id=au.AccountId
                WHERE au.AccountId=@AccountId AND au.UserId=@UserId AND au.IsDeleted=0 AND a.Status='active'
            ) THEN 1 ELSE 0 END AS bit)", new { AccountId = accountId, UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsProductManagerAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Products
            WHERE ID = @ProductId AND Manager_User_ID = @UserId AND Deleted_At IS NULL",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Products WHERE ID = @Id AND Deleted_At IS NULL",
            new { Id = productId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<string?> GetProductNameAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Name FROM dbo.Products WHERE ID = @ProductId AND Deleted_At IS NULL",
            new { ProductId = productId }, cancellationToken: cancellationToken));
    }

    public async Task<ProductAuditSnapshot?> GetProductAuditSnapshotAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<ProductAuditSnapshot>(new CommandDefinition(@"
            SELECT
                ID AS Id,
                ISNULL(Name, '') AS Name,
                ISNULL(Description, '') AS Description,
                ISNULL(Manager_User_ID, 0) AS ManagerUserId,
                CAST(ISNULL(Status, 0) AS bit) AS Status,
                ProductImageUrl AS ProductImageUrl
            FROM dbo.Products
            WHERE ID = @ProductId AND Deleted_At IS NULL",
            new { ProductId = productId }, cancellationToken: cancellationToken));
    }

    public async Task<(IReadOnlyCollection<ProductSummaryDto> Items, int Total)> GetProductsAsync(int userId, int page, int pageSize, string? search = null, string? status = null, CancellationToken cancellationToken = default, bool legacyInlineLogos = false, int? accountId = null)
    {
        var totalStopwatch = Stopwatch.StartNew();
        var openElapsedMs = 0L;
        var queryElapsedMs = 0L;

        await using var connection = _database.CreateConnection();
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var statusFilter = NormalizeStatusFilter(status);
        var args = new
        {
            UserId = userId,
            AccountId = accountId,
            LegacyInlineLogos = legacyInlineLogos,
            Offset = (page - 1) * pageSize,
            PageSize = pageSize,
            SearchPattern = string.IsNullOrWhiteSpace(search) ? null : $"%{LiteralBackslash(search.Trim())}%",
            StatusFilter = statusFilter
        };

        try
        {
            var openStopwatch = Stopwatch.StartNew();
            await connection.OpenAsync(CancellationToken.None);
            openElapsedMs = openStopwatch.ElapsedMilliseconds;

            var queryStopwatch = Stopwatch.StartNew();
            using var grid = await connection.QueryMultipleAsync(new CommandDefinition(DirectorySql(_database.Dialect), args, cancellationToken: CancellationToken.None));
            var products = (await grid.ReadAsync<ProductSummaryDto>()).ToList();
            var total = await grid.ReadFirstOrDefaultAsync<int>();
            queryElapsedMs = queryStopwatch.ElapsedMilliseconds;

            return (products, total);
        }
        finally
        {
            totalStopwatch.Stop();
            if (totalStopwatch.ElapsedMilliseconds >= SlowQueryThresholdMs)
            {
                _logger.LogWarning(
                    "Slow products query. UserId={UserId}, ElapsedMs={ElapsedMs}, OpenMs={OpenMs}, QueryMs={QueryMs}, Page={Page}, PageSize={PageSize}, Search={HasSearch}, Status={Status}",
                    userId,
                    totalStopwatch.ElapsedMilliseconds,
                    openElapsedMs,
                    queryElapsedMs,
                    page,
                    pageSize,
                    !string.IsNullOrWhiteSpace(search),
                    statusFilter ?? "all");
            }
        }
    }

    public async Task<ProductUpdateResponseDto> UpdateProductAsync(int id, ProductUpdateDto dto, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await ProductNameStorage.ValidateAsync(connection, null, dto.name, cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string? savedLogo = null;
        string? currentLogo = null;
        var commitStarted = false;
        try
        {
            currentLogo = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                $"SELECT ProductImageUrl FROM dbo.Products{_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@id{_database.Dialect.ForUpdate()}",
                new { id }, transaction, cancellationToken: cancellationToken));
            await RequireEligibleManagerAsync(connection, transaction, id, dto.manager_user_id, cancellationToken);
            savedLogo = _logos == null ? dto.productImageUrl : await _logos.SaveAsync(id, dto.productImageUrl, currentLogo, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(@"UPDATE dbo.Products SET Name=@name,Description=@description,
                Manager_User_ID=@manager_user_id,Status=@status,ProductImageUrl=@saved WHERE ID=@id",
                new { id, dto.name, dto.description, dto.manager_user_id, dto.status, saved = savedLogo }, transaction, cancellationToken: cancellationToken));
            commitStarted = true;
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch
        {
            // An uncertain commit must retain its object. A confirmed pre-commit rollback may clean up only this new object.
            if (!commitStarted)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                if (_logos != null && savedLogo != null && savedLogo != currentLogo)
                    await _logos.DeleteNewAsync(savedLogo, CancellationToken.None);
            }
            throw;
        }
        return new ProductUpdateResponseDto
        {
            message = "Product updated successfully",
            product = new ProductUpdateRespDto
            {
                id = id,
                name = dto.name,
                managerUserId = dto.manager_user_id,
                status = dto.status,
                productImageUrl = PrivateImageData.LogoUrl(id, savedLogo)
            }
        };
    }

    /// <summary>A new manager must be an active user who owns the product or is an active member. The current manager may stay.</summary>
    private static async Task RequireEligibleManagerAsync(DbConnection connection, DbTransaction transaction, int productId, int managerUserId, CancellationToken cancellationToken)
    {
        await AccessRowLocks.HoldAsync(transaction, productId, managerUserId, cancellationToken);
        var eligible = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Products p
                WHERE p.ID = @productId AND p.Deleted_At IS NULL AND (p.Manager_User_ID = @managerUserId OR (
                    EXISTS (SELECT 1 FROM dbo.Users u WHERE u.ID = @managerUserId AND u.Is_Delete = 0 AND u.Is_Active = 1)
                    AND (p.Owner_User_ID = @managerUserId OR EXISTS (
                        SELECT 1 FROM dbo.Product_Users pu
                        WHERE pu.Product_ID = p.ID AND pu.User_ID = @managerUserId
                          AND ISNULL(pu.IS_DELETED, 0) = 0 AND ISNULL(pu.Status, 1) = 1))))
            ) THEN 1 ELSE 0 END AS bit)",
            new { productId, managerUserId }, transaction, cancellationToken: cancellationToken));
        if (!eligible)
            throw new ProductManagerNotEligibleException();
    }

    public async Task<bool> DeleteProductAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Products SET Deleted_At = SYSUTCDATETIME() WHERE ID = @Id AND Deleted_At IS NULL",
            new { Id = id }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<ProductCreatedResponseDto> CreateProductAsync(ProductCreateDto dto, int userId, int? accountId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string? savedLogo = null;
        var commitStarted = false;
        try
        {
            await ProductNameStorage.ValidateAsync(connection, transaction, dto.name, cancellationToken);
            if (_saas)
                await RequireAccountAdmissionAsync(connection, transaction, accountId, userId, cancellationToken);
            else
                accountId ??= await InstallationAccount.EnsureAsync(connection, transaction, userId, cancellationToken);
            var newId = await InsertProductAsync(connection, transaction, dto, userId, accountId, cancellationToken);

            savedLogo = _logos == null ? dto.productImageUrl : await _logos.SaveAsync(newId, dto.productImageUrl, null, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.Products SET ProductImageUrl=@savedLogo WHERE ID=@newId",
                new { savedLogo, newId }, transaction, cancellationToken: cancellationToken));
            await SeedDefaultProductColumnsAsync(connection, transaction, newId, cancellationToken);
            await AddInitialOwnerAsync(connection, transaction, newId, userId, cancellationToken);

            commitStarted = true;
            await transaction.CommitAsync(CancellationToken.None);
            return new ProductCreatedResponseDto
            {
                message = "Product created successfully",
                product = new ProductCreatedDto
                {
                    id = newId,
                    name = dto.name,
                    owner_user_id = userId,
                    manager_user_id = userId,
                    status = dto.status,
                    productImageUrl = PrivateImageData.LogoUrl(newId, savedLogo)
                }
            };
        }
        catch
        {
            if (!commitStarted)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                if (_logos != null && savedLogo != null)
                    await _logos.DeleteNewAsync(savedLogo, CancellationToken.None);
            }
            throw;
        }
    }

    /// <summary>SaaS only: takes the account lock, then checks the actor's account role and the plan's product limit.</summary>
    private static async Task RequireAccountAdmissionAsync(DbConnection connection, DbTransaction transaction, int? accountId, int userId, CancellationToken cancellationToken)
    {
        if (!accountId.HasValue)
            throw new UnauthorizedAccessException("Explicit account required.");
        await AccountQuotaTransaction.LockAsync(connection, transaction, accountId.Value, cancellationToken);
        var allowed = await connection.ExecuteScalarAsync<bool>(new CommandDefinition($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.AccountUsers au{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
              JOIN dbo.Accounts a ON a.Id=au.AccountId WHERE au.AccountId=@accountId AND au.UserId=@userId
              AND au.IsDeleted=0 AND au.Role IN ('owner','admin') AND a.Status='active'{connection.Dialect().ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { accountId, userId }, transaction, cancellationToken: cancellationToken));
        if (!allowed)
            throw new UnauthorizedAccessException("Account product creation permission denied.");
        await AccountQuotaTransaction.EnsureAsync(connection, transaction, accountId.Value, "MaxProducts", cancellationToken);
    }

    private static Task<int> InsertProductAsync(DbConnection connection, DbTransaction transaction, ProductCreateDto dto, int userId, int? accountId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId, ProductImageUrl)
            VALUES (@Name, @Description, @UserId, @UserId, @Status, @AccountId, @ProductImageUrl){connection.Dialect().ReturnIdentity("ID")}",
            new
            {
                Name = dto.name,
                Description = dto.description ?? string.Empty,
                UserId = userId,
                Status = dto.status,
                AccountId = accountId,
                ProductImageUrl = string.IsNullOrWhiteSpace(dto.productImageUrl) ? null : dto.productImageUrl.Trim()
            },
            transaction,
            cancellationToken: cancellationToken));

    private static Task AddInitialOwnerAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, IS_DELETED, RoleId, Status)
            VALUES (@ProductId, @UserId, 0, @RoleId, 1)",
            new { ProductId = productId, UserId = userId, RoleId = ProductRoles.InitialOwnerRoleId },
            transaction,
            cancellationToken: cancellationToken));

    private static async Task SeedDefaultProductColumnsAsync(DbConnection connection, DbTransaction transaction, int productId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.ProductColumns
                (ProductId, ColumnName, ColumnLabel, ColumnOrder, Icon, Color, Status, IsDefault, CreatedAt, IsDeleted)
            VALUES
                (@ProductId, 'todo', 'Todo', 0, N'📋', 'blue', 'todo', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'inprogress', 'In Progress', 1, N'⏳', 'purple', 'inprogress', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'review', 'Review', 2, N'👀', 'yellow', 'review', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'done', 'Done', 3, N'✅', 'green', 'done', 1, {TurkeySqlTime.Now}, 0);",
            new { ProductId = productId },
            transaction,
            cancellationToken: cancellationToken));
    }

    /// <summary>A backslash has a meaning in LIKE on PostgreSQL only.</summary>
    private string LiteralBackslash(string search)
        => _database.Provider == DatabaseProvider.PostgreSql ? search.Replace(@"\", @"\\") : search;

    /// <summary>Unknown status values mean no filter.</summary>
    private static string? NormalizeStatusFilter(string? status)
    {
        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
            return "active";
        return string.Equals(status, "inactive", StringComparison.OrdinalIgnoreCase) ? "inactive" : null;
    }
}
