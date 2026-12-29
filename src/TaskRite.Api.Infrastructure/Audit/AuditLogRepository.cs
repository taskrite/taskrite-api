using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Audit;

public sealed class AuditLogRepository : IAuditLogRepository
{
    private const string DetailSql = @"
            SELECT
                al.*,
                actorProfile.AvatarUrl AS ActorAvatarUrl,
                actorProfile.AvatarUrl AS ActorProfileImageUrl,
                targetProfile.AvatarUrl AS TargetAvatarUrl,
                targetProfile.AvatarUrl AS TargetProfileImageUrl
            FROM dbo.Audit_Logs al
            LEFT JOIN dbo.User_Profiles actorProfile ON actorProfile.User_ID = al.ActorUserId
            LEFT JOIN dbo.User_Profiles targetProfile ON targetProfile.User_ID = al.TargetUserId";

    private readonly TaskRiteDatabase _database;
    private readonly InstallationTimeZone _timeZone;

    public AuditLogRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
        _timeZone = InstallationTimeZone.From(configuration);
    }

    public async Task<AuditUserSnapshot> GetUserSnapshotAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var snapshot = await connection.QueryFirstOrDefaultAsync<AuditUserSnapshot>(new CommandDefinition(@"
            SELECT
                u.ID AS UserId,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), ''),
                    NULLIF(LTRIM(RTRIM(up.Name)), ''),
                    NULLIF(LTRIM(RTRIM(u.Username)), ''),
                    N'User'
                ) AS DisplayName,
                ISNULL(u.Username, '') AS Username,
                NULLIF(u.Mail, '') AS Email
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE u.ID = @UserId",
            new { UserId = userId }, cancellationToken: cancellationToken));

        return snapshot ?? new AuditUserSnapshot { UserId = userId };
    }

    public async Task<bool> CanViewProductAuditAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Products p
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
              AND (
                    p.Owner_User_ID = @UserId
                 OR p.Manager_User_ID = @UserId
                 OR EXISTS (
                    SELECT 1
                    FROM dbo.Product_Users pu
                    INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
                    WHERE pu.Product_ID = p.ID
                      AND pu.User_ID = @UserId
                      AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
                      AND pr.CanManageMembers = 1
                 )
              )",
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> CanViewDepartmentAuditAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Departments d
            INNER JOIN dbo.Products p ON p.ID = d.Product_ID AND p.Deleted_At IS NULL
            WHERE d.ID = @DepartmentId
              AND d.Product_ID = @ProductId
              AND (
                    p.Owner_User_ID = @UserId
                 OR p.Manager_User_ID = @UserId
                 OR d.Created_By = @UserId
                 OR EXISTS (
                    SELECT 1
                    FROM dbo.Product_Users pu
                    INNER JOIN dbo.ProductRoles pr ON pr.Id = pu.RoleId
                    WHERE pu.Product_ID = p.ID
                      AND pu.User_ID = @UserId
                      AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
                      AND pr.CanManageMembers = 1
                 )
              )",
            new { ProductId = productId, DepartmentId = departmentId, UserId = userId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task InsertAsync(AuditLogRecord record, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.Audit_Logs
            (
                ProductId, DepartmentId, ActorUserId, ActorDisplayNameSnapshot, ActorUsernameSnapshot, ActorEmailSnapshot,
                Action, EntityType, EntityId, EntityDisplayName, TargetUserId, TargetDisplayNameSnapshot,
                Description, OldValuesJson, NewValuesJson, ChangedFieldsJson, MetadataJson,
                IpAddress, UserAgent, CorrelationId, RequestId, Source, Severity, IsSuccess, FailureReason, CreatedAt
            )
            VALUES
            (
                @ProductId, @DepartmentId, @ActorUserId, @ActorDisplayNameSnapshot, @ActorUsernameSnapshot, @ActorEmailSnapshot,
                @Action, @EntityType, @EntityId, @EntityDisplayName, @TargetUserId, @TargetDisplayNameSnapshot,
                @Description, @OldValuesJson, @NewValuesJson, @ChangedFieldsJson, @MetadataJson,
                @IpAddress, @UserAgent, @CorrelationId, @RequestId, @Source, @Severity, @IsSuccess, @FailureReason, SYSUTCDATETIME()
            )",
            record, cancellationToken: cancellationToken));
    }

    public async Task<PagedAuditLogResultDto> GetProductAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
    {
        query.DepartmentId = null;
        return await GetAuditLogsAsync(query, AuditLogScope.Product, cancellationToken);
    }

    public async Task<PagedAuditLogResultDto> GetDepartmentAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default)
    {
        if (!query.DepartmentId.HasValue || query.DepartmentId <= 0)
        {
            return new PagedAuditLogResultDto
            {
                Page = Math.Max(1, query.Page),
                PageSize = Math.Clamp(query.PageSize, 1, 100),
                Summary = new AuditSummaryDto()
            };
        }

        return await GetAuditLogsAsync(query, AuditLogScope.Department, cancellationToken);
    }

    private async Task<PagedAuditLogResultDto> GetAuditLogsAsync(ProductAuditLogQuery query, AuditLogScope scope, CancellationToken cancellationToken)
    {
        query.Page = Math.Max(1, query.Page);
        query.PageSize = Math.Clamp(query.PageSize, 1, 100);
        var offset = (query.Page - 1) * query.PageSize;
        var sortDirection = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";

        var where = BuildWhereClause(query, scope);
        var parameters = BuildParameters(query, _timeZone);
        parameters.Add("Offset", offset);
        parameters.Add("PageSize", query.PageSize);

        await using var connection = _database.CreateConnection();
        var items = await connection.QueryAsync<ProductAuditLogListItemDto, string?, ProductAuditLogListItemDto>(new CommandDefinition($@"
            SELECT
                al.Id,
                al.Action,
                al.EntityType,
                al.DepartmentId,
                al.EntityId,
                al.EntityDisplayName,
                al.ActorUserId,
                al.ActorDisplayNameSnapshot AS ActorDisplayName,
                actorProfile.AvatarUrl AS ActorAvatarUrl,
                actorProfile.AvatarUrl AS ActorProfileImageUrl,
                al.TargetUserId,
                al.TargetDisplayNameSnapshot AS TargetDisplayName,
                targetProfile.AvatarUrl AS TargetAvatarUrl,
                targetProfile.AvatarUrl AS TargetProfileImageUrl,
                al.Description,
                al.Severity,
                al.IsSuccess,
                al.CreatedAt,
                al.CorrelationId,
                al.ChangedFieldsJson
            FROM dbo.Audit_Logs al
            LEFT JOIN dbo.User_Profiles actorProfile ON actorProfile.User_ID = al.ActorUserId
            LEFT JOIN dbo.User_Profiles targetProfile ON targetProfile.User_ID = al.TargetUserId
            {where}
            ORDER BY al.CreatedAt {sortDirection}, al.Id {sortDirection}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY",
            parameters, cancellationToken: cancellationToken),
            (item, changedFieldsJson) =>
            {
                item.ChangedFieldCount = CountChangedFields(changedFieldsJson);
                return item;
            },
            splitOn: "ChangedFieldsJson");

        var total = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            SELECT COUNT(1)
            FROM dbo.Audit_Logs al
            {where}",
            parameters, cancellationToken: cancellationToken));

        var summary = await connection.QueryFirstAsync<AuditSummaryDto>(new CommandDefinition($@"
            SELECT
                COUNT(1) AS TotalEvents,
                ISNULL(SUM(CASE WHEN Severity = 'Critical' THEN 1 ELSE 0 END), 0) AS CriticalEvents,
                ISNULL(SUM(CASE WHEN IsSuccess = 0 THEN 1 ELSE 0 END), 0) AS FailedEvents,
                COUNT(DISTINCT ActorUserId) AS UniqueActors,
                ISNULL(SUM(CASE WHEN CreatedAt >= {_database.Dialect.DateAdd("day", "-7", "SYSUTCDATETIME()")} THEN 1 ELSE 0 END), 0) AS ChangesThisWeek,
                MAX(CreatedAt) AS LastActivity,
                MAX(CreatedAt) AS LastEventAt
            FROM dbo.Audit_Logs al
            {where}",
            parameters, cancellationToken: cancellationToken));

        return new PagedAuditLogResultDto
        {
            Items = items.AsList(),
            TotalCount = total,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalPages = (int)Math.Ceiling(total / (double)query.PageSize),
            Summary = summary
        };
    }

    public async Task<ProductAuditLogDetailDto?> GetAuditLogDetailAsync(int productId, long auditLogId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<AuditLogRecord>(new CommandDefinition(DetailSql + @"
            WHERE al.ProductId = @ProductId AND al.Id = @Id AND al.DepartmentId IS NULL",
            new { ProductId = productId, Id = auditLogId }, cancellationToken: cancellationToken));

        return row == null ? null : MapDetail(row);
    }

    public async Task<ProductAuditLogDetailDto?> GetDepartmentAuditLogDetailAsync(int productId, int departmentId, long auditLogId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<AuditLogRecord>(new CommandDefinition(DetailSql + @"
            WHERE al.ProductId = @ProductId AND al.DepartmentId = @DepartmentId AND al.Id = @Id",
            new { ProductId = productId, DepartmentId = departmentId, Id = auditLogId }, cancellationToken: cancellationToken));

        return row == null ? null : MapDetail(row);
    }

    private static string BuildWhereClause(ProductAuditLogQuery query, AuditLogScope scope)
    {
        var filters = new List<string> { "al.ProductId = @ProductId" };
        filters.Add(scope == AuditLogScope.Department ? "al.DepartmentId = @DepartmentId" : "al.DepartmentId IS NULL");

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            filters.Add(@"(
                al.Action LIKE @SearchPattern ESCAPE '~'
                OR al.ActorDisplayNameSnapshot LIKE @SearchPattern ESCAPE '~'
                OR al.TargetDisplayNameSnapshot LIKE @SearchPattern ESCAPE '~'
                OR al.EntityDisplayName LIKE @SearchPattern ESCAPE '~'
                OR al.Description LIKE @SearchPattern ESCAPE '~'
                OR al.EntityId = @SearchExact
            )");
        }
        if (!string.IsNullOrWhiteSpace(query.Action))
            filters.Add("al.Action = @Action");
        if (!string.IsNullOrWhiteSpace(query.EntityType))
            filters.Add("al.EntityType = @EntityType");
        if (query.ActorUserId.HasValue)
            filters.Add("al.ActorUserId = @ActorUserId");
        if (query.TargetUserId.HasValue)
            filters.Add("al.TargetUserId = @TargetUserId");
        if (!string.IsNullOrWhiteSpace(query.Severity))
            filters.Add("al.Severity = @Severity");
        if (query.IsSuccess.HasValue)
            filters.Add("al.IsSuccess = @IsSuccess");
        if (query.DateFrom.HasValue)
            filters.Add("al.CreatedAt >= @DateFrom");
        if (query.DateTo.HasValue)
            filters.Add("al.CreatedAt < @DateToExclusive");
        return "WHERE " + string.Join(" AND ", filters);
    }

    private static DynamicParameters BuildParameters(ProductAuditLogQuery query, InstallationTimeZone timeZone)
    {
        var parameters = new DynamicParameters();
        parameters.Add("ProductId", query.ProductId);
        parameters.Add("DepartmentId", query.DepartmentId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // A bracket starts a character class on SQL Server only, so it stands for itself.
            parameters.Add("SearchPattern", $"%{query.Search.Trim().Replace("~", "~~").Replace("[", "~[")}%");
            parameters.Add("SearchExact", query.Search.Trim());
        }
        parameters.Add("Action", query.Action);
        parameters.Add("EntityType", query.EntityType);
        parameters.Add("ActorUserId", query.ActorUserId);
        parameters.Add("TargetUserId", query.TargetUserId);
        parameters.Add("Severity", query.Severity);
        parameters.Add("IsSuccess", query.IsSuccess);
        // Audit entries are stored in UTC; the filter names calendar days.
        parameters.Add("DateFrom", query.DateFrom is { } from ? timeZone.ToUtc(from) : null);
        parameters.Add("DateToExclusive", query.DateTo is { } to ? timeZone.ToUtc(timeZone.ToWallTime(to).Date.AddDays(1)) : null);
        return parameters;
    }

    private enum AuditLogScope
    {
        Product,
        Department
    }

    private static int CountChangedFields(string? json) => ParseJson(json) switch
    {
        { ValueKind: JsonValueKind.Array } array => array.GetArrayLength(),
        { ValueKind: JsonValueKind.Object } fields => fields.EnumerateObject().Count(),
        _ => 0
    };

    private static JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyCollection<string> ParseStringArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();
        try
        {
            return JsonSerializer.Deserialize<IReadOnlyCollection<string>>(json) ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static ProductAuditLogDetailDto MapDetail(AuditLogRecord row)
    {
        var changedFields = ParseStringArray(row.ChangedFieldsJson);
        return new ProductAuditLogDetailDto
        {
            Id = row.Id,
            Action = row.Action,
            EntityType = row.EntityType,
            DepartmentId = row.DepartmentId,
            EntityId = row.EntityId,
            EntityDisplayName = row.EntityDisplayName,
            ActorUserId = row.ActorUserId,
            ActorDisplayName = row.ActorDisplayNameSnapshot,
            ActorAvatarUrl = row.ActorAvatarUrl,
            ActorProfileImageUrl = row.ActorProfileImageUrl,
            TargetUserId = row.TargetUserId,
            TargetDisplayName = row.TargetDisplayNameSnapshot,
            TargetAvatarUrl = row.TargetAvatarUrl,
            TargetProfileImageUrl = row.TargetProfileImageUrl,
            Description = row.Description,
            Severity = row.Severity,
            IsSuccess = row.IsSuccess,
            CreatedAt = row.CreatedAt,
            ChangedFieldCount = changedFields.Count,
            CorrelationId = row.CorrelationId,
            OldValues = ParseJson(row.OldValuesJson),
            NewValues = ParseJson(row.NewValuesJson),
            ChangedFields = changedFields,
            Metadata = ParseJson(row.MetadataJson),
            IpAddress = row.IpAddress,
            UserAgent = row.UserAgent,
            RequestId = row.RequestId,
            FailureReason = row.FailureReason,
            Source = row.Source
        };
    }
}
