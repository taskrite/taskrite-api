using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketChatRepository
{
    Task<IReadOnlyCollection<int>> GetUserDepartmentsAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<SupportTicketChatItem>> SearchAccessibleTicketsAsync(int productId, int userId, IReadOnlyCollection<int> departmentIds, string? search, CancellationToken cancellationToken = default);
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<bool> CanAccessChatGroupAsync(int productId, int groupId, int userId, CancellationToken cancellationToken = default);
    Task<SupportTicketChatItem?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task AddSupportTicketMessageAsync(int groupId, int userId, SupportTicketChatItem ticket, CancellationToken cancellationToken = default);
}

