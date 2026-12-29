using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Finds a support ticket to share and posts a reference to it in a conversation.</summary>
public interface IChatSupportTicketShareService
{
    /// <summary>The latest tickets the caller may see in the product, or every match when a search text is given.</summary>
    Task<ChatResult<List<SharedTicketDto>>> FindTicketsAsync(ChatCaller caller, int productId, string search);
    Task<ChatResult<TicketSummaryDto>> GetTicketAsync(ChatCaller caller, int ticketId);
    Task<ChatResult<TicketDataResponseDto<TicketSummaryDto>>> ShareAsync(ChatCaller caller, SendSupportTicketMessageDto dto);
}
