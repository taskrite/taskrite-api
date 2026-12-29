using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>Chat events that more than one service publishes.</summary>
internal static class ChatRealtimeEvents
{
    /// <summary>The clients that have joined a conversation.</summary>
    public static IClientProxy Conversation(this IRealtimeNotifier realtime, int groupId)
        => realtime.Clients.Group(SignalRGroupNames.Chat(groupId));

    public static Task PublishConversationListChangedAsync(
        this IRealtimeNotifier realtime, int productId, int groupId, IEnumerable<int> userIds)
    {
        // Addressed to users: new members have not joined the conversation's SignalR group yet.
        return realtime.Clients.Users(userIds.Distinct().Select(id => id.ToString()).ToList())
            .SendAsync("ConversationListChanged", new { productId, groupId });
    }

    public static async Task PublishPinnedMessagesChangedAsync(this IRealtimeNotifier realtime, MessagePinChange change)
    {
        try
        {
            await realtime.Conversation(change.GroupId).SendAsync("PinnedMessagesChanged", change);
        }
        catch { /* the change is committed; other members see it on their next load */ }
    }

    /// <summary>Shows a saved server-written activity message, then refreshes every member's conversation list.</summary>
    public static async Task PublishGroupActivityAsync(
        this IRealtimeNotifier realtime,
        IChatQueryRepository chatQueries,
        GroupActivityMessage activity,
        CancellationToken cancellationToken = default)
    {
        await realtime.Conversation(activity.GroupId).SendAsync("ReceiveMessage", new ChatMessageResponseDto
        {
            id = activity.MessageId.ToString(),
            groupId = activity.GroupId,
            userId = activity.ActorId,
            username = activity.Actor.Username,
            name = activity.Actor.Name,
            surname = activity.Actor.Surname,
            avatarUrl = activity.Actor.AvatarUrl,
            message = activity.Content,
            sentAt = activity.SentAt
        }, cancellationToken);
        var members = await chatQueries.GetGroupMembersAsync(activity.GroupId);
        await realtime.PublishConversationListChangedAsync(
            activity.ProductId, activity.GroupId, members.Select(member => member.UserId));
    }
}

/// <summary>A saved activity message and what is needed to show it.</summary>
internal sealed record GroupActivityMessage(
    int MessageId,
    int ProductId,
    int GroupId,
    int ActorId,
    UserDisplayInfo Actor,
    string Content,
    DateTime SentAt);
