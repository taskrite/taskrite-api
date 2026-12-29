using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Messaging;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed partial class ChatMutationRepository
{
    private const string MentionEvent = "chat-mention";

    private static async Task AppendMentionIntentAsync(DurableSend send, int messageId, int[] recipients)
    {
        if (recipients.Length == 0)
            return;
        // No raw chat body, attachment bytes, URL credential or token in this payload.
        await NotificationOutboxStore.AppendAsync(send.Connection, send.Transaction, MentionScope(send, messageId), new CreateNotificationMessage
        {
            UserIds = recipients,
            Title = "You were mentioned in a chat",
            Content = "Open the conversation to read the message.",
            Category = "mention",
            Icon = ChatMentionNotification.Icon,
            ActionUrl = ChatMentionNotification.ActionUrl(send.GroupId, messageId, send.ProductId),
            ActorUserId = send.SenderId,
            ConversationId = send.GroupId,
            ChatMessageId = messageId
        }, send.CancellationToken);
    }

    /// <summary>A replay may only claim that its mentions were captured when the outbox still holds exactly that event.</summary>
    private static async Task RequireReplayIntentAsync(DurableSend send, int messageId, int[] recipients)
    {
        if (recipients.Length == 0)
            return;
        var scope = MentionScope(send, messageId);
        var eventId = NotificationOutboxContract.EventId(scope);
        var row = await send.Connection.QuerySingleOrDefaultAsync<OutboxReplayPayload>(send.Command($@"
SELECT Payload,PayloadHash FROM dbo.NotificationOutboxV1{send.Dialect.Hint("HOLDLOCK")}
WHERE EventId=@eventId AND DedupKey=@key AND AccountId=@accountId AND ProductId=@productId AND AggregateId=@messageId
AND EventType='chat-mention' AND SchemaVersion=1 AND OperationId=@operation{send.Dialect.ForShare()}",
            new { eventId, key = NotificationOutboxContract.Identity(scope), accountId = send.AccountId, productId = send.ProductId, messageId, operation = scope.OperationId }));
        if (row is null)
            throw new DurableChatException(503, "chat_notification_intent_unverified");
        var message = NotificationOutboxContract.Decode(new(eventId, Guid.Empty, 0, 0, send.AccountId, send.ProductId, MentionEvent, 1, messageId, scope.OperationId, row.Payload, row.PayloadHash));
        if (!message.UserIds.SequenceEqual(recipients.Distinct().Order()) || message.ConversationId != send.GroupId || message.ActorUserId != send.SenderId)
            throw new DurableChatException(503, "chat_notification_intent_unverified");
    }

    private static NotificationOutboxScope MentionScope(DurableSend send, int messageId)
        => new(send.AccountId, send.ProductId, MentionEvent, messageId, $"message:{messageId}");

    private sealed record OutboxReplayPayload(string Payload, byte[] PayloadHash);
}
