using System.Data.Common;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatTaskShareService(
    IConfiguration configuration,
    IWorkItemAccessService workItemAccess) : IChatTaskShareService
{
    private const int MaxSearchLength = 100;
    private const string Unassigned = "Unassigned";

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<List<TaskListItemDto>>> FindTasksAsync(ChatCaller caller, int productId, string search)
    {
        var hasSearch = !string.IsNullOrWhiteSpace(search);
        if (hasSearch && search.Length > MaxSearchLength)
            return ChatError.Invalid("Search text can be at most 100 characters.");
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        if (await ChatUserQueries.FindUserIdAsync(connection, caller.Username) is not { } userId)
            return ChatError.Unauthorized;
        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
            return ChatError.Forbidden;

        // Without a search text only the latest tasks are offered.
        var top = hasSearch ? "" : _database.Dialect.Top("5");
        var limit = hasSearch ? "" : _database.Dialect.Limit("5");
        var searchCondition = hasSearch
            ? @"
              AND (t.Title LIKE @search ESCAPE '\'
                   OR ISNULL(u.Username, t.Assignee) LIKE @search ESCAPE '\'
                   OR t.Status LIKE @search ESCAPE '\'
                   OR c.ColumnName LIKE @search ESCAPE '\')"
            : "";
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
            SELECT{top}
                t.Id,
                t.AssigneeId,
                t.Title,
                t.Priority,
                t.DueDate,
                t.Status,
                ISNULL(u.Username, t.Assignee) as AssignedTo,
                c.ColumnName as StatusColumn
            FROM dbo.Tasks t
            LEFT JOIN dbo.Users u ON u.ID = t.AssigneeId
            LEFT JOIN dbo.ProductColumns c ON c.Id = t.ProductColumnId
            WHERE t.ProductId = @productId
              AND (t.IsDeleted = 0 OR t.IsDeleted IS NULL)
              {searchCondition}
            ORDER BY t.Id DESC{limit}
        ";
        command.AddParameter("@productId", productId);
        if (hasSearch)
            command.AddParameter("@search", ChatUserQueries.ContainsPattern(search));

        var tasks = new List<TaskListItemDto>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tasks.Add(new TaskListItemDto
            {
                taskId = reader.GetInt32(0),
                taskOwner = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                title = reader.StringOrNull(2) ?? "",
                priority = reader.StringOrNull(3) ?? "",
                dueDate = reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                statusText = reader.StringOrNull(5) ?? "",
                assignedTo = reader.StringOrNull(6) ?? Unassigned,
                statusColumn = reader.StringOrNull(7) ?? ""
            });
        }
        return tasks;
    }

    public async Task<ChatResult<TaskDetailDto>> GetTaskAsync(ChatCaller caller, int taskId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessTaskAsync(taskId, caller.UserId))
            return ChatError.Forbidden;
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT
                t.Id,
                t.AssigneeId,
                t.Title,
                t.Priority,
                t.DueDate,
                t.Status,
                ISNULL(u.Username, t.Assignee) as AssignedTo,
                c.ColumnName as StatusColumn,
                t.Description
            FROM dbo.Tasks t
            LEFT JOIN dbo.Users u ON u.ID = t.AssigneeId
            LEFT JOIN dbo.ProductColumns c ON c.Id = t.ProductColumnId
            WHERE t.Id = @taskId
              AND (t.IsDeleted = 0 OR t.IsDeleted IS NULL)
        ";
        command.AddParameter("@taskId", taskId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return ChatError.NotFound();
        return new TaskDetailDto
        {
            taskId = reader.GetInt32(0),
            taskOwner = reader.IsDBNull(1) ? null : reader.GetInt32(1),
            title = reader.StringOrNull(2) ?? "",
            priority = reader.StringOrNull(3) ?? "",
            dueDate = reader.IsDBNull(4) ? null : reader.GetDateTime(4),
            statusText = reader.StringOrNull(5) ?? "",
            assignedTo = reader.StringOrNull(6) ?? Unassigned,
            statusColumn = reader.StringOrNull(7) ?? "",
            description = reader.StringOrNull(8) ?? ""
        };
    }

    public async Task<ChatResult<TaskResponseDto>> ShareAsync(ChatCaller caller, SendTaskMessageDto dto)
    {
        if (dto == null || dto.GroupId <= 0 || dto.TaskId <= 0)
            return ChatError.Invalid("Invalid data.");
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        if (await ChatUserQueries.FindUserIdAsync(connection, caller.Username) is not { } userId)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(dto.GroupId, userId))
            return ChatError.Forbidden;
        if (!await workItemAccess.CanAccessTaskAsync(dto.TaskId, userId))
            return ChatError.Forbidden;
        if (!await TaskExistsAsync(connection, dto.TaskId))
            return ChatError.NotFound("Task not found");

        // The message carries only a reference: each reader loads the task with their own rights.
        await ChatShareMessages.InsertAsync(connection, dto.GroupId, userId, TaskShareContent.TaskReference(dto.TaskId));
        return new TaskResponseDto { Success = true, TaskData = new { taskId = dto.TaskId, referenceOnly = true } };
    }

    private static async Task<bool> TaskExistsAsync(DbConnection connection, int taskId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
                    SELECT
                        t.Id,
                        t.AssigneeId,
                        t.Title,
                        t.Priority,
                        t.DueDate,
                        ISNULL(t.Status, c.ColumnName) as StatusText,
                        ISNULL(u.Username, t.Assignee) as AssignedTo,
                        c.ColumnName as StatusColumn
                    FROM dbo.Tasks t
                    LEFT JOIN dbo.Users u ON u.ID = t.AssigneeId
                    LEFT JOIN dbo.ProductColumns c ON c.Id = t.ProductColumnId
                    WHERE t.Id = @taskId";
        command.AddParameter("@taskId", taskId);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync();
    }
}
