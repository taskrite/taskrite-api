using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatReactionService(
    IRealtimeNotifier realtime,
    IWorkItemAccessService workItemAccess,
    IChatReactionRepository reactions) : IChatReactionService
{
    private const int MaxEmojiLength = 16;

    public async Task<ChatResult<ActionResponseDto>> ToggleAsync(ChatCaller caller, ToggleReactionDto dto)
    {
        if (dto == null || dto.MessageId <= 0 || string.IsNullOrWhiteSpace(dto.Emoji))
            return ChatError.Invalid("Invalid data.");
        if (dto.Emoji.Length > MaxEmojiLength)
            return ChatError.Invalid("Invalid emoji.");
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatMessageAsync(dto.MessageId, caller.UserId))
            return ChatError.Forbidden;
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        var result = await reactions.ToggleReactionAsync(dto.MessageId, caller.UserId, dto.Emoji);
        if (result.GroupId.HasValue)
        {
            await realtime.Conversation(result.GroupId.Value).SendAsync("ReactionUpdated", new ReactionUpdatedDto
            {
                MessageId = dto.MessageId.ToString(),
                Emoji = dto.Emoji,
                Username = caller.Username,
                Action = result.WasAdded ? "add" : "remove"
            });
        }
        return new ActionResponseDto { Success = true, Action = result.WasAdded ? "added" : "removed" };
    }

    public async Task<ChatResult<List<MessageReactionGroup>>> GetReactionsAsync(ChatCaller caller, int messageId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatMessageAsync(messageId, caller.UserId))
            return ChatError.Forbidden;

        var rows = await reactions.GetMessageReactionsAsync(messageId);
        return rows
            .GroupBy(reaction => reaction.Emoji)
            .Select(emoji => new MessageReactionGroup(
                emoji.Key,
                emoji.Count(),
                emoji.Select(reaction => new MessageReactionUser(reaction.Username, reaction.UserId, reaction.CreatedAt)).ToList()))
            .ToList();
    }
}
