using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketChatService
{
    Task<OperationResult<IReadOnlyCollection<SupportTicketChatItem>>> SearchAccessibleTicketsAsync(int productId, string? search, CancellationToken cancellationToken = default);
    Task<OperationResult<SupportTicketChatItem>> SendTicketMessageAsync(SendSupportTicketMessageRequest request, CancellationToken cancellationToken = default);
}

