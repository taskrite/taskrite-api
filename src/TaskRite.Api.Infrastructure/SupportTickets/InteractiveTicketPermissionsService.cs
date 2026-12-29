using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class InteractiveTicketPermissionsService : IInteractiveTicketPermissionsService
{
    private const string TicketExistsSql =
        "SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Support_Tickets_Interactive WHERE ID=@ticketId AND Product_ID=@productId AND Is_Deleted=0) THEN 1 ELSE 0 END AS bit)";

    private readonly TaskRiteDatabase _database;

    public InteractiveTicketPermissionsService(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<OperationResult<InteractiveTicketPermissionsDto>> GetAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(TicketExistsSql, new { ticketId, productId }, cancellationToken: cancellationToken));
        if (!exists)
            return OperationResult<InteractiveTicketPermissionsDto>.NotFound();
        if (!await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken))
            return OperationResult<InteractiveTicketPermissionsDto>.Forbidden();
        var assign = await InteractiveTicketAuthorization.CanAssignAsync(connection, productId, userId, cancellationToken);
        var delete = await InteractiveTicketAuthorization.CanDeleteAsync(connection, productId, ticketId, userId, cancellationToken);
        // Recheck eligibility after discovery; mutations always re-authorize independently.
        if (!await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken))
            return OperationResult<InteractiveTicketPermissionsDto>.Forbidden();
        return OperationResult<InteractiveTicketPermissionsDto>.Success(
            new InteractiveTicketPermissionsDto(1, ticketId, productId, userId, true, true, true, assign, delete));
    }
}
