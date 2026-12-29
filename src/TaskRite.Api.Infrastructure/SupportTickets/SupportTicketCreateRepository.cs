using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketCreateRepository : ISupportTicketCreateRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly bool _supportOperations;

    public SupportTicketCreateRepository(IConfiguration configuration)
    {
        _supportOperations = SupportOperationsSettings.IsEnabled(configuration);
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await SupportTicketActorReader.ReadContextAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<bool> IsDepartmentInProductAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM Departments
            WHERE ID = @DepartmentId
              AND Product_ID = @ProductId
              AND Is_Deleted = 0",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));

        return count > 0;
    }

    public async Task<DepartmentNotificationTarget?> GetDepartmentNotificationTargetAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<DepartmentNotificationTarget>(new CommandDefinition(@"
            SELECT
                ID AS DepartmentId,
                Name AS DepartmentName,
                NULLIF(LTRIM(RTRIM(ISNULL(Email, ''))), '') AS Email
            FROM Departments
            WHERE ID = @DepartmentId
              AND Product_ID = @ProductId
              AND Is_Deleted = 0",
            new { ProductId = productId, DepartmentId = departmentId },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CreateAsync(int productId, int userId, CreateSupportTicketRequest request, int fromDepartmentId, TicketActorContext actor, CancellationToken cancellationToken = default)
        => (await CreateWithReceiptAsync(productId, userId, request, fromDepartmentId, actor, cancellationToken)).TicketId;

    public async Task<SupportTicketCreateWrite> CreateWithReceiptAsync(int productId, int userId, CreateSupportTicketRequest request, int fromDepartmentId, TicketActorContext actor, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            CreateReceipt? receipt = null;
            if (request.IdempotencyKey != null)
            {
                receipt = await SupportTicketCreateReceiptStore.LockAsync(connection, transaction, productId, userId, request.IdempotencyKey, request, cancellationToken);
                var earlierWrite = await SupportTicketCreateReceiptStore.FindEarlierWriteAsync(connection, transaction, receipt, cancellationToken);
                if (earlierWrite != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return earlierWrite;
                }
            }

            var ticketId = await InsertTicketAsync(connection, transaction, productId, userId, request, fromDepartmentId, actor, cancellationToken);
            if (receipt != null)
                await SupportTicketCreateReceiptStore.SaveAsync(connection, transaction, receipt, ticketId, cancellationToken);
            if (_supportOperations)
                await SupportOperationNotifications.Append(connection, transaction, ticketId, "TicketCreated", "created", userId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return new SupportTicketCreateWrite(ticketId);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>Writes the ticket and its "created" history entry.</summary>
    private static async Task<int> InsertTicketAsync(
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int userId,
        CreateSupportTicketRequest request,
        int fromDepartmentId,
        TicketActorContext actor,
        CancellationToken cancellationToken)
    {
        var ticketId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO Support_Tickets
                (Product_ID, Title, Description, Status, Priority, From_Department, To_Department,
                 Created_By, Created_At, Updated_At, Is_Deleted)
            VALUES
                (@ProductId, @Title, @Description, 'open', @Priority, @FromDept, @ToDept,
                 @CreatedBy, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, 0){connection.Dialect().ReturnIdentity("ID")}",
            new
            {
                ProductId = productId,
                Title = request.Title,
                Description = request.Description ?? "",
                Priority = request.Priority ?? "medium",
                FromDept = fromDepartmentId,
                ToDept = request.ToDepartment,
                CreatedBy = userId
            },
            transaction,
            cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO Support_Ticket_History
                (Ticket_ID, Action_Type, Field_Changed, Old_Value, New_Value,
                 Actor_User_ID, Actor_Name, Actor_Department, Notes, Created_At)
            VALUES
                (@TicketId, 'created', NULL, NULL, 'open',
                 @ActorUserId, @ActorName, @ActorDepartment, NULL, {TurkeySqlTime.Now})",
            new
            {
                TicketId = ticketId,
                ActorUserId = userId,
                ActorName = actor.ActorName,
                ActorDepartment = fromDepartmentId.ToString()
            },
            transaction,
            cancellationToken: cancellationToken));

        return ticketId;
    }
}
