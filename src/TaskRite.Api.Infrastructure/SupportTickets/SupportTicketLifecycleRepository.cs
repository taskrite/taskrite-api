using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketLifecycleRepository : ISupportTicketLifecycleRepository
{
    private readonly TaskRiteDatabase _database;

    public SupportTicketLifecycleRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanDeleteAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await SupportTicketActorReader.ReadContextAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<bool> DeleteTicketAsync(int productId, int ticketId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        // The actor's current product membership and department access are part of the delete itself.
        // The membership and department rows stay stable until commit, so a concurrent revocation either
        // completes first (and the delete matches no row) or waits for this delete to finish.
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);

        try
        {
            await SupportTicketAccessLocks.HoldAsync(transaction, productId, userId, cancellationToken);
            var dialect = connection.Dialect();
            var deletable = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
                SELECT st.ID FROM dbo.Support_Tickets_Interactive st{dialect.Hint("UPDLOCK,HOLDLOCK")}
                WHERE st.ID = @TicketId
                  AND st.Product_ID = @ProductId
                  AND {InteractiveTicketAuthorization.DeletePredicate}{dialect.ForUpdate("st")}",
                new { TicketId = ticketId, ProductId = productId, UserId = userId },
                transaction,
                cancellationToken: cancellationToken));

            if (deletable == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.Support_Tickets_Interactive
                SET Is_Deleted = 1, Updated_At = {TurkeySqlTime.Now}
                WHERE ID = @TicketId",
                new { TicketId = ticketId },
                transaction,
                cancellationToken: cancellationToken));

            await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO Support_Ticket_History
                    (Ticket_ID, Action_Type, Field_Changed, Old_Value, New_Value,
                     Actor_User_ID, Actor_Name, Actor_Department, Notes, Created_At)
                VALUES
                    (@TicketId, 'deleted', NULL, NULL, NULL,
                     @ActorUserId, @ActorName, @ActorDepartment, NULL, {TurkeySqlTime.Now})",
                new
                {
                    TicketId = ticketId,
                    ActorUserId = userId,
                    ActorName = actor.ActorName,
                    ActorDepartment = actor.DepartmentId?.ToString()
                },
                transaction,
                cancellationToken: cancellationToken));

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
