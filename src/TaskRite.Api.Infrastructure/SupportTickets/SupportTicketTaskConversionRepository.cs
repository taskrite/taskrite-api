using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketTaskConversionRepository : ISupportTicketTaskConversionRepository
{
    private const int MaxTaskTitleLength = 300;

    private readonly INotificationDispatcher? _notifications;
    private readonly ILogger<SupportTicketTaskConversionRepository> _logger;
    private readonly TaskRiteDatabase _database;

    public SupportTicketTaskConversionRepository(
        IConfiguration configuration,
        INotificationDispatcher? notifications = null,
        ILogger<SupportTicketTaskConversionRepository>? logger = null)
    {
        _notifications = notifications;
        _logger = logger ?? NullLogger<SupportTicketTaskConversionRepository>.Instance;
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanUseDepartmentScopeAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    private static async Task<bool> CanAccessTicketCoreAsync(DbConnection connection, int productId, int ticketId, int userId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM dbo.Support_Tickets_Interactive st
            WHERE st.ID = @TicketId
              AND st.Product_ID = @ProductId
              AND st.Is_Deleted = 0
              AND (
                    st.Created_By = @UserId
                    OR st.Assigned_To = @UserId
                    OR st.From_Department IN (
                        SELECT du.Department_ID
                        FROM Department_Users du
                        INNER JOIN Departments d ON d.ID = du.Department_ID
                        WHERE du.User_ID = @UserId
                          AND du.Is_Deleted = 0
                          AND d.Product_ID = @ProductId
                          AND d.Is_Deleted = 0
                    )
                    OR st.To_Department IN (
                        SELECT du.Department_ID
                        FROM Department_Users du
                        INNER JOIN Departments d ON d.ID = du.Department_ID
                        WHERE du.User_ID = @UserId
                          AND du.Is_Deleted = 0
                          AND d.Product_ID = @ProductId
                          AND d.Is_Deleted = 0
                    )
              )",
            new { ProductId = productId, TicketId = ticketId, UserId = userId },
            transaction, cancellationToken: cancellationToken));

        return count > 0;
    }

    public async Task<SupportTicketForTaskConversion?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<SupportTicketForTaskConversion>(new CommandDefinition(@"
            SELECT Id, Title, Description, Status, Priority,
                   From_Department, To_Department, Created_By, Assigned_To
            FROM dbo.Support_Tickets_Interactive
            WHERE ID = @TicketId AND Product_ID = @ProductId AND Is_Deleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));
    }

    public async Task<int?> ResolveProductColumnAsync(int productId, int? productColumnId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        if (!productColumnId.HasValue || productColumnId <= 0)
        {
            return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
                SELECT MIN(Id)
                FROM ProductColumns
                WHERE ProductId = @ProductId AND IsDeleted = 0",
                new { ProductId = productId },
                cancellationToken: cancellationToken));
        }

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM ProductColumns
            WHERE Id = @ProductColumnId AND ProductId = @ProductId AND IsDeleted = 0",
            new { ProductColumnId = productColumnId.Value, ProductId = productId },
            cancellationToken: cancellationToken));

        return exists > 0 ? productColumnId.Value : null;
    }

    public async Task<string> GetDisplayNameAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await SupportTicketActorReader.ReadDisplayNameAsync(connection, null, userId, cancellationToken);
    }

    public async Task<TicketTaskConversionResult> ConvertAsync(int productId, int ticketId, int userId, ConvertTicketToTaskDto request, SupportTicketForTaskConversion ticket, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);

        var committed = false;
        try
        {
            var current = await LockAuthorizedTicketAsync(connection, transaction, productId, ticketId, userId, cancellationToken);
            await RequireProductColumnAsync(connection, transaction, productId, request.ProductColumnId, cancellationToken);
            var assigneeId = await ResolveAssigneeAsync(connection, transaction, productId, request, current.Assigned_To ?? userId, cancellationToken);
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > MaxTaskTitleLength || request.StoryPoints < 0)
                throw new ArgumentException("Invalid task fields.");
            if (request.SprintId.HasValue)
                await RequireOpenSprintAsync(connection, transaction, productId, request.SprintId.Value, cancellationToken);
            request.Title = request.Title.Trim();
            await ApplyAssigneeAsync(connection, transaction, request, assigneeId, cancellationToken);

            var now = TurkeyTime.Now;
            var taskId = await InsertTaskAsync(connection, transaction, productId, ticketId, userId, request, now, cancellationToken);
            if (request.SprintId.HasValue)
                await AddToSprintAsync(connection, transaction, taskId, request.SprintId.Value, userId, cancellationToken);
            await LinkTaskAsync(connection, transaction, productId, ticketId, taskId, userId, now, cancellationToken);
            await RecordHistoryAsync(connection, transaction, ticketId, taskId, request.Title, userId, cancellationToken);
            var linkedTasks = await ReadLinkedTasksAsync(connection, productId, ticketId, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            committed = true;
            await PersonalWorkNotifications.AssignmentCommittedAsync(connection, _notifications, _logger, productId, taskId, userId, null, assigneeId);

            return new TicketTaskConversionResult
            {
                TaskId = taskId,
                Title = request.Title ?? "",
                LinkedTasks = linkedTasks
            };
        }
        catch
        {
            if (!committed)
                await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Serializes conversions of this ticket and validates the current row, never the caller's snapshot.</summary>
    private static async Task<SupportTicketForTaskConversion> LockAuthorizedTicketAsync(
        DbConnection connection, DbTransaction transaction, int productId, int ticketId, int userId, CancellationToken cancellationToken)
    {
        await SupportTicketAccessLocks.HoldAsync(transaction, productId, userId, cancellationToken);
        var dialect = connection.Dialect();
        var current = await connection.QuerySingleOrDefaultAsync<SupportTicketForTaskConversion>(new CommandDefinition($@"
            SELECT ID AS Id, Title, Assigned_To, Created_By FROM dbo.Support_Tickets_Interactive{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE ID=@ticketId AND Product_ID=@productId AND Is_Deleted=0{dialect.ForUpdate()}",
            new { ticketId, productId },
            transaction,
            cancellationToken: cancellationToken));
        if (userId <= 0 || current == null
            || !await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, cancellationToken, transaction)
            || !await CanAccessTicketCoreAsync(connection, productId, ticketId, userId, transaction, cancellationToken))
            throw new UnauthorizedAccessException("Conversion is unavailable in the current scope.");
        return current;
    }

    private static async Task RequireProductColumnAsync(DbConnection connection, DbTransaction transaction, int productId, int? columnId, CancellationToken cancellationToken)
    {
        var isAvailable = columnId.HasValue && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM ProductColumns WHERE Id=@id AND ProductId=@productId AND IsDeleted=0{connection.Dialect().ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { id = columnId, productId },
            transaction,
            cancellationToken: cancellationToken));
        if (!isAvailable)
            throw new ArgumentException("A current product column is required.");
    }

    /// <summary>
    /// The user the task goes to: the requested principal, else the requested user, else <paramref name="defaultUserId"/>.
    /// Only active members of the product qualify.
    /// </summary>
    private static async Task<int?> ResolveAssigneeAsync(
        DbConnection connection, DbTransaction transaction, int productId, ConvertTicketToTaskDto request, int defaultUserId, CancellationToken cancellationToken)
    {
        int? assigneeId = request.AssigneeId ?? defaultUserId;
        if (request.AssigneePrincipalId > 0)
        {
            var principal = await connection.QuerySingleOrDefaultAsync<ConversionPrincipal>(new CommandDefinition(
                "SELECT Principal_Type AS Kind, User_ID AS UserId FROM Principals WHERE ID=@id",
                new { id = request.AssigneePrincipalId },
                transaction,
                cancellationToken: cancellationToken));
            if (principal is not { Kind: "USER" })
                throw new ArgumentException("Assignee is unavailable.");
            if (request.AssigneeId.HasValue && request.AssigneeId != principal.UserId)
                throw new ArgumentException("Assignee identity does not match.");
            assigneeId = principal.UserId;
        }

        if (!assigneeId.HasValue)
            return null;

        var isAvailable = await TaskAccessPolicy.HasProductAccessAsync(connection, productId, assigneeId.Value, cancellationToken, transaction)
            && await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Users WHERE ID=@id AND Is_Delete=0 AND Is_Active=1) THEN 1 ELSE 0 END AS bit)",
                new { id = assigneeId },
                transaction,
                cancellationToken: cancellationToken));
        if (!isAvailable)
            throw new ArgumentException("Assignee is unavailable in this product.");
        return assigneeId;
    }

    /// <summary>The sprint must be a current, unfinished sprint of the same product.</summary>
    private static async Task RequireOpenSprintAsync(DbConnection connection, DbTransaction transaction, int productId, int sprintId, CancellationToken cancellationToken)
    {
        var isOpen = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM TaskSprints WHERE Id=@id AND ProductId=@productId AND IsDeleted=0 AND Status<>'completed'{connection.Dialect().ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { id = sprintId, productId },
            transaction,
            cancellationToken: cancellationToken));
        if (!isOpen)
            throw new ArgumentException("The selected sprint is unavailable.");
    }

    /// <summary>Makes the display name, user id and principal id on the request describe the resolved assignee.</summary>
    private static async Task ApplyAssigneeAsync(
        DbConnection connection, DbTransaction transaction, ConvertTicketToTaskDto request, int? assigneeId, CancellationToken cancellationToken)
    {
        if (assigneeId.HasValue)
            request.Assignee = await SupportTicketActorReader.ReadDisplayNameAsync(connection, transaction, assigneeId.Value, cancellationToken);
        request.AssigneeId = assigneeId;
        if (!request.AssigneePrincipalId.HasValue && assigneeId.HasValue)
        {
            request.AssigneePrincipalId = await connection.QueryFirstOrDefaultAsync<int?>(new CommandDefinition(
                "SELECT MIN(ID) FROM Principals WHERE User_ID=@id AND Principal_Type='USER'",
                new { id = assigneeId },
                transaction,
                cancellationToken: cancellationToken));
        }
    }

    private static Task<int> InsertTaskAsync(
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int ticketId,
        int userId,
        ConvertTicketToTaskDto request,
        DateTime now,
        CancellationToken cancellationToken)
    {
        DateTime? dueDate = DateTime.TryParse(request.DueDate, out var parsedDueDate) ? parsedDueDate : null;
        var tags = request.Tags?.Length > 0 ? request.Tags : ["support-ticket", $"ticket-{ticketId}"];

        return connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO Tasks
            (ProductId, Title, Description, ProductColumnId, Priority, Assignee, AssigneeId,
             AssigneePrincipalId, DueDate, Tags, StoryPoints, CreatedAt, UpdatedAt,
             CreatedBy, UpdatedBy, IsDeleted)
            VALUES
            (@ProductId, @Title, @Description, @ProductColumnId, @Priority, @Assignee, @AssigneeId,
             @AssigneePrincipalId, @DueDate, @Tags, @StoryPoints, @Now, @Now,
             @CreatedBy, @UpdatedBy, 0){connection.Dialect().ReturnIdentity()}",
            new
            {
                ProductId = productId,
                request.Title,
                request.Description,
                request.ProductColumnId,
                request.Priority,
                request.Assignee,
                request.AssigneeId,
                request.AssigneePrincipalId,
                DueDate = dueDate,
                Tags = JsonSerializer.Serialize(tags),
                request.StoryPoints,
                Now = now,
                CreatedBy = userId,
                UpdatedBy = userId
            },
            transaction,
            cancellationToken: cancellationToken));
    }

    private static Task AddToSprintAsync(DbConnection connection, DbTransaction transaction, int taskId, int sprintId, int userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO TaskSprintAssignments (TaskId, SprintId, AddedAt, AddedBy, IsDeleted)
            VALUES (@TaskId, @SprintId, SYSUTCDATETIME(), @UserId, 0)",
            new { TaskId = taskId, SprintId = sprintId, UserId = userId },
            transaction,
            cancellationToken: cancellationToken));

    private static Task LinkTaskAsync(DbConnection connection, DbTransaction transaction, int productId, int ticketId, int taskId, int userId, DateTime now, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO SupportTicketTaskLinks
            (ProductId, TicketId, TaskId, CreatedAt, CreatedBy, IsDeleted)
            VALUES (@ProductId, @TicketId, @TaskId, @Now, @CreatedBy, 0)",
            new { ProductId = productId, TicketId = ticketId, TaskId = taskId, Now = now, CreatedBy = userId },
            transaction,
            cancellationToken: cancellationToken));

    /// <summary>Records the conversion on both sides: in the ticket history and in the task history.</summary>
    private static async Task RecordHistoryAsync(
        DbConnection connection, DbTransaction transaction, int ticketId, int taskId, string taskTitle, int userId, CancellationToken cancellationToken)
    {
        var actorName = await SupportTicketActorReader.ReadDisplayNameAsync(connection, transaction, userId, cancellationToken);
        await SupportTicketHistoryWriter.InsertAsync(connection, transaction,
            new SupportTicketHistoryEntry(ticketId, "task_created", userId, actorName, ActorDepartment: null)
            {
                FieldChanged = "Task",
                NewValue = taskId.ToString(),
                Notes = $"Task created: #{taskId} - {taskTitle}"
            }, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO Task_History (Task_ID,Action_Type,Actor_User_ID,Actor_Name,Actor_Department,Notes,Created_At)
            VALUES (@taskId,'Task Created',@userId,@actor,NULL,@notes,{TurkeySqlTime.Now})",
            new { taskId, userId, actor = actorName, notes = $"Created from support ticket #{ticketId}" },
            transaction,
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyCollection<LinkedTaskDto>> GetLinkedTasksAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ReadLinkedTasksAsync(connection, productId, ticketId, null, cancellationToken);
    }

    private static async Task<IReadOnlyCollection<LinkedTaskDto>> ReadLinkedTasksAsync(DbConnection connection, int productId, int ticketId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var tasks = await connection.QueryAsync<LinkedTaskDto>(new CommandDefinition(@"
                SELECT
                    t.Id,
                    t.Title,
                    COALESCE(NULLIF(pc.ColumnName, ''), NULLIF(t.Status, '')) AS Status,
                    t.Priority,
                    t.Assignee,
                    t.ProductColumnId,
                    t.CreatedAt
                FROM SupportTicketTaskLinks l
                INNER JOIN Tasks t ON t.Id = l.TaskId AND t.ProductId = l.ProductId AND t.IsDeleted = 0
                LEFT JOIN ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
                INNER JOIN dbo.Support_Tickets_Interactive st ON st.ID=l.TicketId AND st.Product_ID=l.ProductId AND st.Is_Deleted=0
                WHERE l.ProductId = @ProductId
                  AND l.TicketId = @TicketId
                  AND l.IsDeleted = 0
                ORDER BY l.CreatedAt DESC",
            new { ProductId = productId, TicketId = ticketId },
            transaction, cancellationToken: cancellationToken));

        return tasks.ToList();
    }

    private sealed class ConversionPrincipal
    {
        public string Kind { get; set; } = "";
        public int? UserId { get; set; }
    }
}
