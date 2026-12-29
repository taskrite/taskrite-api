using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketUpdateRepository : ISupportTicketUpdateRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly bool _supportOperations;

    public SupportTicketUpdateRepository(IConfiguration configuration)
    {
        _supportOperations = SupportOperationsSettings.IsEnabled(configuration);
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<bool> CanAssignTicketAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanAssignAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<SupportTicketUpdateState?> GetStateAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<SupportTicketUpdateState>(new CommandDefinition(@"
            SELECT
                Status AS OldStatus,
                Assigned_To AS OldAssigned,
                Priority AS OldPriority,
                To_Department AS ToDepartmentId
            FROM dbo.Support_Tickets_Interactive
            WHERE ID = @TicketId
              AND Product_ID = @ProductId
              AND Is_Deleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> IsUserInProductAsync(int productId, int targetUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM Product_Users
            WHERE Product_ID = @ProductId
              AND User_ID = @UserId
              AND Is_Deleted = 0",
            new { ProductId = productId, UserId = targetUserId },
            cancellationToken: cancellationToken));

        return count > 0;
    }

    public async Task<bool> IsUserInDepartmentForProductAsync(int productId, int targetUserId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM Department_Users du
            INNER JOIN Departments d ON du.Department_ID = d.ID
            WHERE du.User_ID = @UserId
              AND du.Department_ID = @DepartmentId
              AND d.Product_ID = @ProductId
              AND d.Is_Deleted = 0
              AND du.Is_Deleted = 0",
            new { ProductId = productId, UserId = targetUserId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));

        return count > 0;
    }

    public async Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await SupportTicketActorReader.ReadContextAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<SupportTicketUpdateResult?> UpdateAsync(int productId, int ticketId, int userId, UpdateSupportTicketRequest request, SupportTicketUpdateState state, TicketActorContext actor, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            var newStatus = request.Status ?? state.OldStatus ?? "open";
            var newPriority = request.Priority ?? state.OldPriority ?? "medium";
            var newAssigned = request.AssignedTo;

            var affected = await UpdateTicketAsync(connection, transaction, productId, ticketId, state, newStatus, newPriority, newAssigned, cancellationToken);
            if (affected == 0)
                throw new SupportTicketConcurrencyException();

            var changes = SupportTicketUpdateChanges.Between(request, state);
            var history = new HistoryRecorder(connection, transaction, ticketId, userId, actor, cancellationToken);
            if (changes.Status)
                await history.StatusChangedAsync(state.OldStatus, newStatus);
            if (changes.Priority)
                await history.PriorityChangedAsync(state.OldPriority, newPriority);
            if (changes.Assignment)
                await history.AssignmentChangedAsync(state.OldAssigned, newAssigned);

            if (_supportOperations && changes.Assignment)
                await SupportOperationNotifications.Append(connection, transaction, ticketId, "TicketAssigned", Guid.NewGuid().ToString("N"), userId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new SupportTicketUpdateResult
            {
                NewStatus = newStatus,
                NewPriority = newPriority,
                NewAssigned = newAssigned,
                OldStatus = state.OldStatus,
                OldPriority = state.OldPriority,
                OldAssigned = state.OldAssigned,
                Actor = actor,
                StatusChanged = changes.Status,
                PriorityChanged = changes.Priority,
                AssignmentChanged = changes.Assignment
            };
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>Updates the ticket only while it still has the state the caller validated. Returns 0 when it changed.</summary>
    private static async Task<int> UpdateTicketAsync(
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int ticketId,
        SupportTicketUpdateState state,
        string newStatus,
        string newPriority,
        int? newAssigned,
        CancellationToken cancellationToken)
    {
        return await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Support_Tickets_Interactive
            SET Status = @Status,
                Assigned_To = @AssignedTo,
                Priority = @Priority,
                Updated_At = {TurkeySqlTime.Now},
                Completed_At = CASE
                    WHEN LOWER(@Status) IN ('resolved','closed','completed') AND Completed_At IS NULL
                     AND LOWER(LTRIM(RTRIM(ISNULL(Status,'')))) NOT IN ('resolved','closed','completed') THEN {TurkeySqlTime.Now}
                    ELSE Completed_At END
            WHERE ID = @TicketId
              AND Product_ID = @ProductId
              AND Is_Deleted = 0
              AND ISNULL(Status,'') = ISNULL(@OldStatus,'')
              AND ISNULL(Priority,'') = ISNULL(@OldPriority,'')
              AND (Assigned_To=@OldAssigned OR (Assigned_To IS NULL AND @OldAssigned IS NULL))
              AND (To_Department=@OldDepartment OR (To_Department IS NULL AND @OldDepartment IS NULL))",
            new
            {
                OldStatus = state.OldStatus,
                OldPriority = state.OldPriority,
                OldAssigned = state.OldAssigned,
                OldDepartment = state.ToDepartmentId,
                TicketId = ticketId,
                ProductId = productId,
                Status = newStatus,
                AssignedTo = newAssigned,
                Priority = newPriority
            },
            transaction,
            cancellationToken: cancellationToken));
    }

    /// <summary>Writes one history entry per changed field, all by the same actor in the same transaction.</summary>
    private sealed class HistoryRecorder(
        DbConnection connection, DbTransaction transaction, int ticketId, int actorUserId, TicketActorContext actor, CancellationToken cancellationToken)
    {
        public async Task StatusChangedAsync(string? oldStatus, string newStatus)
        {
            await InsertAsync("status_changed", "status", oldStatus, newStatus);
            var wasClosed = oldStatus?.Trim().ToLowerInvariant() is "resolved" or "closed" or "completed";
            if (wasClosed && newStatus is not ("resolved" or "closed" or "completed"))
                await InsertAsync("reopened", "status", oldStatus, newStatus, "Original completion and SLA history preserved");
        }

        public Task PriorityChangedAsync(string? oldPriority, string newPriority)
            => InsertAsync("priority_changed", "priority", oldPriority, newPriority);

        public async Task AssignmentChangedAsync(int? oldAssignee, int? newAssignee)
        {
            var oldName = await AssigneeNameAsync(oldAssignee);
            var newName = await AssigneeNameAsync(newAssignee);
            await InsertAsync("assignment_changed", "assigned_to", oldName, newName);
        }

        private async Task<string> AssigneeNameAsync(int? userId) => userId.HasValue
            ? await SupportTicketActorReader.ReadDisplayNameAsync(connection, transaction, userId.Value, cancellationToken)
            : "Unassigned";

        private Task InsertAsync(string actionType, string field, string? oldValue, string? newValue, string? notes = null)
            => SupportTicketHistoryWriter.InsertAsync(connection, transaction,
                new SupportTicketHistoryEntry(ticketId, actionType, actorUserId, actor.ActorName, actor.DepartmentName)
                {
                    FieldChanged = field,
                    OldValue = oldValue,
                    NewValue = newValue,
                    Notes = notes
                }, cancellationToken);
    }
}
