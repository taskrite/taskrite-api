using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Todos;
using TaskRite.Api.Application.Todos.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Todos;

public sealed class TodoRepository : ITodoRepository
{
    private const string TodoWithChecklistSql = @"
            SELECT t.Id, t.UserId, t.Title, t.Description, t.Priority, t.Status,
                   t.DueDate, t.CompletedAt, t.Tags, t.CreatedAt, t.UpdatedAt,
                   LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))) AS Assignee,
                   (SELECT COUNT(*) FROM dbo.UserTodoSubTasks s WHERE s.TodoId = t.Id) AS ChecklistTotal,
                   (SELECT COUNT(*) FROM dbo.UserTodoSubTasks s WHERE s.TodoId = t.Id AND s.IsCompleted = 1) AS ChecklistCompleted
            FROM dbo.UserTodos t
            LEFT JOIN dbo.User_Profiles up ON up.ID = t.AssigneeProfileId";

    private const string OwnedSubTaskSql = @"
            SELECT s.Id, s.TodoId, s.Title, s.IsCompleted, s.CreatedAt
            FROM dbo.UserTodoSubTasks s
            INNER JOIN dbo.UserTodos t ON t.Id = s.TodoId";

    private readonly TaskRiteDatabase _database;

    public TodoRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyCollection<TodoItemModel>> ListAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var todos = await connection.QueryAsync<TodoItemModel>(new CommandDefinition(TodoWithChecklistSql + @"
            WHERE t.UserId = @UserId AND t.IsDeleted = 0
            ORDER BY t.CreatedAt DESC",
            new { UserId = userId },
            cancellationToken: cancellationToken));

        return todos.ToList();
    }

    public async Task<IReadOnlyCollection<TodoItemModel>> SearchAsync(int userId, string term, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var todos = await connection.QueryAsync<TodoItemModel>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("@Limit")} t.Id, t.UserId, t.Title, t.Description, t.Priority, t.Status,
                   t.DueDate, t.CompletedAt, t.Tags, t.CreatedAt, t.UpdatedAt,
                   LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))) AS Assignee,
                   0 AS ChecklistTotal, 0 AS ChecklistCompleted
            FROM dbo.UserTodos t
            LEFT JOIN dbo.User_Profiles up ON up.ID = t.AssigneeProfileId
            WHERE t.UserId = @UserId AND t.IsDeleted = 0
              AND (t.Title LIKE @Pattern ESCAPE '!' OR t.Description LIKE @Pattern ESCAPE '!' OR t.Tags LIKE @Pattern ESCAPE '!')
            ORDER BY CASE WHEN t.Title LIKE @Pattern ESCAPE '!' THEN 0 ELSE 1 END, t.CreatedAt DESC{_database.Dialect.Limit("@Limit")}",
            new { UserId = userId, Limit = limit, Pattern = "%" + EscapeLike(term) + "%" },
            cancellationToken: cancellationToken));

        return todos.ToList();
    }

    // '!' is the LIKE escape character so user text never acts as a wildcard.
    private static string EscapeLike(string value) =>
        value.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_").Replace("[", "![");

    public async Task<TodoItemModel?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<TodoItemModel>(new CommandDefinition(TodoWithChecklistSql + @"
            WHERE t.Id = @Id AND t.UserId = @UserId AND t.IsDeleted = 0",
            new { Id = id, UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<TodoAssigneeProfile?> GetUserProfileAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<TodoAssigneeProfile>(new CommandDefinition(
            $"SELECT {_database.Dialect.Top("1")} ID AS Id, Name, Surname FROM dbo.User_Profiles WHERE User_ID = @UserId{_database.Dialect.Limit("1")}",
            new { UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CreateAsync(int userId, CreateTodoRequestModel request, int? assigneeProfileId, DateTime? dueDate, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.UserTodos (UserId, Title, Description, Priority, Status, DueDate, Tags, AssigneeProfileId, CreatedAt, CompletedAt)
            VALUES (@UserId, @Title, @Description, @Priority, @Status, @DueDate, @Tags, @AssigneeProfileId, {TurkeySqlTime.Now}, CASE WHEN LOWER(@Status) = 'done' THEN {TurkeySqlTime.Now} ELSE NULL END){_database.Dialect.ReturnIdentity("Id")}",
            new
            {
                UserId = userId,
                request.Title,
                request.Description,
                Priority = request.Priority ?? "medium",
                Status = request.Status ?? "todo",
                DueDate = dueDate,
                request.Tags,
                AssigneeProfileId = assigneeProfileId
            },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> ExistsForUserAsync(int id, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.UserTodos
            WHERE Id = @Id AND UserId = @UserId AND IsDeleted = 0",
            new { Id = id, UserId = userId },
            cancellationToken: cancellationToken));

        return exists > 0;
    }

    public async Task<bool> IsValidStatusAsync(string status, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var code = await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
            "SELECT Code FROM dbo.TodoStatuses WHERE Code = @Status",
            new { Status = status },
            cancellationToken: cancellationToken));

        return code != null;
    }

    public async Task<bool> UpdateAsync(int id, int userId, UpdateTodoRequestModel request, DateTime? dueDate, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.UserTodos
            SET
                Title       = @Title,
                Description = @Description,
                Priority    = @Priority,
                Status      = @Status,
                DueDate     = @DueDate,
                Tags        = @Tags,
                UpdatedAt   = {TurkeySqlTime.Now},
                CompletedAt = CASE WHEN LOWER(@Status) = 'done' AND Status = 'done' THEN CompletedAt
                                   WHEN LOWER(@Status) = 'done' THEN {TurkeySqlTime.Now}
                                   WHEN LOWER(@Status) <> 'done' THEN NULL
                                   ELSE CompletedAt END
            WHERE Id = @Id AND UserId = @UserId AND IsDeleted = 0;",
            new
            {
                Id = id,
                UserId = userId,
                request.Title,
                request.Description,
                request.Priority,
                request.Status,
                DueDate = dueDate,
                request.Tags
            },
            cancellationToken: cancellationToken));

        return affected > 0;
    }

    public async Task<bool> UpdateContentAsync(int id, int userId, UpdateTodoContentRequestModel request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.UserTodos
            SET
                Title = @Title,
                Description = @Description,
                UpdatedAt = {TurkeySqlTime.Now}
            WHERE Id = @Id
              AND UserId = @UserId
              AND IsDeleted = 0;",
            new
            {
                Id = id,
                UserId = userId,
                request.Title,
                request.Description
            },
            cancellationToken: cancellationToken));

        return affected > 0;
    }

    public async Task<bool> DeleteAsync(int id, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            $"UPDATE dbo.UserTodos SET IsDeleted = 1, DeletedAt = {TurkeySqlTime.Now} WHERE Id = @Id AND UserId = @UserId AND IsDeleted = 0",
            new { Id = id, UserId = userId },
            cancellationToken: cancellationToken));

        return affected > 0;
    }

    public async Task<IReadOnlyCollection<TodoSubTaskModel>> ListSubTasksAsync(int todoId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var rows = await connection.QueryAsync<TodoSubTaskModel>(new CommandDefinition(OwnedSubTaskSql + @"
            WHERE s.TodoId = @TodoId AND t.UserId = @UserId AND t.IsDeleted = 0
            ORDER BY s.CreatedAt ASC",
            new { TodoId = todoId, UserId = userId },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    public async Task<TodoSubTaskModel?> GetSubTaskAsync(int todoId, int subId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<TodoSubTaskModel>(new CommandDefinition(OwnedSubTaskSql + @"
            WHERE s.Id = @SubId AND s.TodoId = @TodoId AND t.UserId = @UserId AND t.IsDeleted = 0",
            new { SubId = subId, TodoId = todoId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CreateSubTaskAsync(int todoId, int userId, string title, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.UserTodoSubTasks (TodoId, Title, IsCompleted, CreatedAt)
            SELECT t.Id, @Title, 0, {TurkeySqlTime.Now}
            FROM dbo.UserTodos t {_database.Dialect.Hint("UPDLOCK, HOLDLOCK")} WHERE t.Id = @TodoId AND t.UserId = @UserId AND t.IsDeleted = 0{_database.Dialect.ForUpdate()}{_database.Dialect.ReturnIdentity("Id")}",
            new { TodoId = todoId, UserId = userId, Title = title },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> UpdateSubTaskAsync(int todoId, int subId, int userId, bool isCompleted, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.UserTodoSubTasks SET
                IsCompleted = @IsCompleted,
                UpdatedAt   = {TurkeySqlTime.Now}
            WHERE Id = @SubId AND TodoId = @TodoId
              AND EXISTS (SELECT 1 FROM dbo.UserTodos t WHERE t.Id = @TodoId AND t.UserId = @UserId AND t.IsDeleted = 0)",
            new { SubId = subId, TodoId = todoId, UserId = userId, IsCompleted = isCompleted },
            cancellationToken: cancellationToken));

        return affected > 0;
    }

    public async Task<bool> DeleteSubTaskAsync(int todoId, int subId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            DELETE FROM dbo.UserTodoSubTasks
            WHERE Id = @SubId AND TodoId = @TodoId
              AND EXISTS (SELECT 1 FROM dbo.UserTodos t WHERE t.Id = @TodoId AND t.UserId = @UserId AND t.IsDeleted = 0)",
            new { SubId = subId, TodoId = todoId, UserId = userId },
            cancellationToken: cancellationToken));

        return affected > 0;
    }
}
