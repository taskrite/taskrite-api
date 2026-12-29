using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Searches the whole history of one conversation, or of every conversation the caller has in a product.</summary>
public interface IChatMessageSearchService
{
    Task<ChatResult<ChatSearchResponse>> SearchAsync(ChatCaller caller, ChatMessageSearchQuery query, CancellationToken cancellationToken);
}
