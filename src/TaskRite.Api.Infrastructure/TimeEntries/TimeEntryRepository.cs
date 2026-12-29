using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.TimeEntries.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.TimeEntries;

public sealed class TimeEntryRepository : ITimeEntryRepository
{
    private readonly TaskRiteDatabase _database;

    public TimeEntryRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<TimeEntryOwnership> GetOwnershipAsync(int timeEntryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var item = await connection.QueryFirstOrDefaultAsync<TimeEntryOwnershipData>(new CommandDefinition(@"
            SELECT ProductId, DeveloperId, CreatedBy
            FROM dbo.TimeEntries
            WHERE Id = @Id AND IsDeleted = 0",
            new { Id = timeEntryId },
            cancellationToken: cancellationToken));

        return item == null
            ? new TimeEntryOwnership(0, 0, 0, false)
            : new TimeEntryOwnership(item.ProductId, item.DeveloperId, item.CreatedBy, true);
    }

    public async Task<string> GetDeveloperFullNameAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var item = await connection.QueryFirstOrDefaultAsync<DeveloperNameData>(new CommandDefinition(@"
            SELECT Name, Surname
            FROM dbo.User_Profiles
            WHERE User_ID = @UserId
            ORDER BY ID",
            new { UserId = userId },
            cancellationToken: cancellationToken));

        return item == null ? "" : $"{item.Name?.Trim()} {item.Surname?.Trim()}".Trim();
    }

    public async Task<IReadOnlyCollection<TimeEntryDto>> GetTimeEntriesAsync(int productId, DateTime startDate, DateTime endDate, int? taskId, int? userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var sql = @"
            SELECT
                te.Id,
                te.ProductId,
                te.Project,
                te.Task,
                te.Category,
                te.Hours,
                te.Date,
                te.Notes,
                LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))) AS Developer,
                te.DeveloperId,
                up.AvatarUrl AS DeveloperAvatarUrl,
                up.AvatarUrl AS DeveloperProfileImageUrl,
                te.StartTime,
                te.EndTime,
                te.CreatedBy,
                te.CreatedAt,
                te.UpdatedAt,
                te.TaskId
            FROM dbo.TimeEntries te
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = te.DeveloperId
            WHERE ProductId = @ProductId
              AND Date >= @StartDate
              AND Date <= @EndDate
              AND IsDeleted = 0";

        if (taskId.HasValue)
            sql += " AND TaskId = @TaskId";
        if (userId.HasValue)
            sql += " AND te.DeveloperId = @UserId";
        sql += " ORDER BY Date DESC, StartTime DESC";

        var records = await connection.QueryAsync<TimeEntryRecord>(new CommandDefinition(sql,
            new { ProductId = productId, StartDate = startDate, EndDate = endDate, TaskId = taskId, UserId = userId },
            cancellationToken: cancellationToken));

        return records.Select(Map).ToList();
    }

    public async Task<int> CreateTimeEntryAsync(TimeEntryCreateData data, CancellationToken cancellationToken = default)
    {
        if (data.DeveloperId <= 0 || data.DeveloperId != data.CreatedBy)
            return 0;
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, data.ProductId, data.CreatedBy, cancellationToken: cancellationToken)
            || !await ProductMutationAccess.TaskAsync(connection, transaction, data.ProductId, data.CreatedBy, data.TaskId, cancellationToken))
            return 0;
        var id = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.TimeEntries(ProductId,Project,Task,Category,Hours,Date,Notes,Developer,DeveloperId,StartTime,EndTime,CreatedBy,CreatedAt,IsDeleted,TaskId)
            VALUES(@ProductId,@Project,@Task,@Category,@Hours,@Date,@Notes,@Developer,@DeveloperId,@StartTime,@EndTime,@CreatedBy,{TurkeySqlTime.Now},0,@TaskId){connection.Dialect().ReturnIdentity()}",
            data, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    public async Task<bool> UpdateTimeEntryAsync(int id, TimeEntryUpdateData data, int actorUserId, int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, actorUserId, cancellationToken: cancellationToken)
            || !await ProductMutationAccess.TaskAsync(connection, transaction, productId, actorUserId, data.TaskId, cancellationToken))
            return false;
        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.TimeEntries SET Project=@Project,Task=@Task,Category=@Category,Hours=@Hours,Date=@Date,
                Notes=@Notes,StartTime=@StartTime,EndTime=@EndTime,TaskId=@TaskId,UpdatedAt={TurkeySqlTime.Now}
            WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0 AND (DeveloperId=@UserId OR CreatedBy=@UserId)",
            new { Id = id, ProductId = productId, UserId = actorUserId, data.Project, data.Task, data.Category, data.Hours, data.Date, data.Notes, data.StartTime, data.EndTime, data.TaskId },
            transaction, cancellationToken: cancellationToken));
        if (rows != 1)
            return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteTimeEntryAsync(int id, int actorUserId, int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, actorUserId, cancellationToken: cancellationToken))
            return false;
        var rows = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.TimeEntries SET IsDeleted=1,UpdatedAt={TurkeySqlTime.Now}
            WHERE Id=@Id AND ProductId=@ProductId AND IsDeleted=0 AND (DeveloperId=@UserId OR CreatedBy=@UserId)",
            new { Id = id, ProductId = productId, UserId = actorUserId }, transaction, cancellationToken: cancellationToken));
        if (rows != 1)
            return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static TimeEntryDto Map(TimeEntryRecord record)
    {
        return new TimeEntryDto
        {
            id = record.Id,
            productId = record.ProductId,
            project = record.Project ?? "",
            task = record.Task ?? "",
            category = record.Category ?? "development",
            hours = record.Hours,
            date = record.Date.ToString("yyyy-MM-dd"),
            notes = record.Notes ?? "",
            developer = record.Developer ?? "",
            developerId = record.DeveloperId,
            developerAvatarUrl = record.DeveloperAvatarUrl,
            developerProfileImageUrl = record.DeveloperProfileImageUrl,
            startTime = record.StartTime?.ToString(@"hh\:mm") ?? "",
            endTime = record.EndTime?.ToString(@"hh\:mm") ?? "",
            createdAt = record.CreatedAt ?? DateTime.MinValue,
            taskId = record.TaskId
        };
    }

    private sealed class TimeEntryRecord
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string? Project { get; set; }
        public string? Task { get; set; }
        public string? Category { get; set; }
        public decimal Hours { get; set; }
        public DateTime Date { get; set; }
        public string? Notes { get; set; }
        public string? Developer { get; set; }
        public int DeveloperId { get; set; }
        public string? DeveloperAvatarUrl { get; set; }
        public string? DeveloperProfileImageUrl { get; set; }
        public TimeSpan? StartTime { get; set; }
        public TimeSpan? EndTime { get; set; }
        public int CreatedBy { get; set; }
        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public int? TaskId { get; set; }
    }

    private sealed class TimeEntryOwnershipData
    {
        public int ProductId { get; set; }
        public int DeveloperId { get; set; }
        public int CreatedBy { get; set; }
    }

    private sealed class DeveloperNameData
    {
        public string? Name { get; set; }
        public string? Surname { get; set; }
    }
}



