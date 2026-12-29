using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketTaskConversionRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketForTaskConversion?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<int?> ResolveProductColumnAsync(int productId, int? productColumnId, CancellationToken cancellationToken = default);
    Task<string> GetDisplayNameAsync(int userId, CancellationToken cancellationToken = default);
    Task<TicketTaskConversionResult> ConvertAsync(int productId, int ticketId, int userId, ConvertTicketToTaskDto request, SupportTicketForTaskConversion ticket, CancellationToken cancellationToken = default);
}

