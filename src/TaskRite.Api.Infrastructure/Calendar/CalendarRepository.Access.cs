using Dapper;
using TaskRite.Api.Application.Calendar;

namespace TaskRite.Api.Infrastructure.Calendar;

// Existence and access checks.
public sealed partial class CalendarRepository
{
    public async Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Products WHERE ID = @ProductId AND Deleted_At IS NULL",
            new { ProductId = productId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> EventExistsAsync(int eventId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.CalendarEvents
            WHERE Id = @EventId AND IsDeleted = 0",
            new { EventId = eventId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<CalendarEventSchedule?> GetEventScheduleAsync(int eventId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<CalendarEventSchedule>(new CommandDefinition(@"
            SELECT StartDateTime, ReminderMinutes
            FROM dbo.CalendarEvents
            WHERE Id = @EventId AND IsDeleted = 0",
            new { EventId = eventId },
            cancellationToken: cancellationToken));
    }

    public async Task<int?> GetEventProductIdAsync(int eventId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<int?>(new CommandDefinition(@"
            SELECT ProductId
            FROM dbo.CalendarEvents
            WHERE Id = @EventId AND IsDeleted = 0",
            new { EventId = eventId },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> CanUserViewEventAsync(int eventId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.CalendarEvents e
            LEFT JOIN dbo.CalendarEventParticipants ep
                ON ep.CalendarEventId = e.Id
               AND ep.UserId = @UserId
               AND ep.IsDeleted = 0
            WHERE e.Id = @EventId
              AND e.IsDeleted = 0
              AND " + CalendarEventSql.VisibleToUser,
            new { EventId = eventId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> CanUserEditEventAsync(int eventId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.CalendarEvents
            WHERE Id = @EventId
              AND OwnerUserId = @UserId
              AND IsDeleted = 0",
            new { EventId = eventId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> CanUserRespondInvitationAsync(int eventId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.CalendarEventParticipants
            WHERE CalendarEventId = @EventId
              AND UserId = @UserId
              AND IsDeleted = 0",
            new { EventId = eventId, UserId = userId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> RelatedTaskExistsAsync(int productId, int taskId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Tasks
            WHERE Id = @TaskId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, TaskId = taskId },
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> DepartmentExistsAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Departments
            WHERE ID = @DepartmentId
              AND Product_ID = @ProductId
              AND Is_Deleted = 0",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));
        return count > 0;
    }
}
