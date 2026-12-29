using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketDetailRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketDetailDto?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TicketResponseDto>> GetResponsesAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TicketAttachmentDto>> GetAttachmentsAsync(int ticketId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<LinkedTaskDto>> GetLinkedTasksAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, SupportTicketSlaPolicy>> GetSlaPoliciesAsync(int productId, CancellationToken cancellationToken = default);
}

