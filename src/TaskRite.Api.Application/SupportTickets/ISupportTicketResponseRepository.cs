using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketResponseRepository
{
    Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default);
    Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<int> AddResponseAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, CancellationToken cancellationToken = default);
    Task<TicketReplyWrite> AddResponseWithReceiptAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, string key, CancellationToken cancellationToken = default);
    /// <summary>True only when the reply receipt schema (migration 0063) is installed in this database.</summary>
    Task<bool> ReplyReceiptSchemaAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<string?> DeleteResponseAsync(int productId, int ticketId, int responseId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default);
}

