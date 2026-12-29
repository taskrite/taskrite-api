namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>What the sender, the outbox and the delivery check must agree on for a chat mention.</summary>
internal static class ChatMentionNotification
{
    public const string Icon = "mention";

    public static string ActionUrl(int groupId, long messageId, int? productId)
        => $"/crm/chat?groupId={groupId}&messageId={messageId}&productId={productId}";
}
