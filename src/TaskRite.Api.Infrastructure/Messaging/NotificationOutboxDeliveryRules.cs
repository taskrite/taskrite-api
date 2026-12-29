using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.SupportOperations;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>What the receiving side checks again before it stores a notification: a queue message alone proves nothing.</summary>
public static class NotificationOutboxDeliveryRules
{
    /// <summary>
    /// Refuses a message that does not match its outbox row, and one that hides that it has a row.
    /// Call it in the transaction of the delivery, before any receipt or notification is inserted.
    /// </summary>
    public static async Task ValidateEnvelopeAsync(DbConnection connection, DbTransaction transaction, CreateNotificationMessage message, CancellationToken ct)
    {
        await NotificationOutboxSchema.RequireAsync(connection, transaction, ct);
        var dialect = connection.Dialect();
        if (message.Outbox is not { } scope)
        {
            // An event is sent only after its row is committed, so a missing row needs no lock: it cannot appear later.
            var rows = await connection.ExecuteScalarAsync<int>(NotificationOutboxSql.Command(
                $"SELECT COUNT(*) FROM dbo.NotificationOutboxV1{dialect.Hint("HOLDLOCK")}WHERE EventId=@MessageId", new { message.MessageId }, transaction, ct));
            if (rows != 0)
                throw new MessageDeliveryException(true);
            return;
        }

        CreateNotificationMessage canonical;
        try
        {
            canonical = NotificationOutboxContract.Canonical(message, scope);
        }
        catch (NotificationOutboxUnavailableException)
        {
            throw new MessageDeliveryException(true);
        }

        if (canonical.MessageId != message.MessageId)
            throw new MessageDeliveryException(true);

        var matches = await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.NotificationOutboxV1{dialect.Hint("HOLDLOCK")}
            WHERE EventId=@MessageId AND AccountId=@AccountId AND ProductId=@ProductId AND EventType=@EventType
            AND AggregateId=@AggregateId AND OperationId=@OperationId AND SchemaVersion=1 AND PayloadHash=@Hash{dialect.ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new
            {
                message.MessageId,
                scope.AccountId,
                scope.ProductId,
                scope.EventType,
                scope.AggregateId,
                scope.OperationId,
                Hash = NotificationOutboxContract.PayloadHash(canonical)
            }, transaction, ct));
        if (!matches)
            throw new MessageDeliveryException(true);
    }

    /// <summary>Whether the user may still see what the notification is about, at the moment of delivery.</summary>
    public static async Task<bool> RecipientAllowedAsync(DbConnection connection, DbTransaction transaction, CreateNotificationMessage message, int userId, CancellationToken ct)
    {
        var scope = message.Outbox ?? throw new MessageDeliveryException(true);
        // SupportOperationNotifications decides about support tickets completely, membership included.
        if (scope.EventType == "support-ticket")
            return message.SupportTicketId == scope.AggregateId
                && message.Icon == "support-ticket"
                && await SupportOperationNotifications.CanDeliver(connection, transaction, scope.ProductId, scope.AggregateId, userId, message.Title, message.ActorUserId, ct);

        if (!await ProductMembershipAccess.HasAccessAsync(connection, scope.ProductId, userId, ct, transaction, scope.AccountId))
            return false;
        if (!await IsActiveUserAsync(connection, transaction, userId, ct))
            return false;

        return scope.EventType switch
        {
            "delivery-followup-request" or "delivery-followup-reminder"
                => message.Icon == "delivery-followup"
                    && await DeliveryFollowupAccess.MayNotifyAsync(connection, transaction, scope.ProductId, scope.AggregateId, userId, message.ActionUrl, ct),
            "support-ticket-reply"
                => message.Icon == SupportTicketReplyNotification.Icon
                    && message.SupportTicketId is null
                    && message.ActionUrl == SupportTicketReplyNotification.ActionUrl(scope.ProductId, scope.AggregateId)
                    && await SupportTicketReplyNotification.RecipientMayReceiveAsync(connection, transaction, scope.ProductId, scope.AggregateId, userId, message.ActorUserId, ct),
            "task-assigned" or "task-unassigned"
                => message.Icon == scope.EventType
                    && message.ActionUrl == PersonalWorkNotifications.TaskUrl(scope.ProductId, scope.AggregateId),
            "chat-mention"
                => IsMentionOf(message, scope)
                    && await IsMentionedInOwnGroupAsync(connection, transaction, message, scope, userId, ct),
            _ => false
        };
    }

    private static async Task<bool> IsActiveUserAsync(DbConnection connection, DbTransaction transaction, int userId, CancellationToken ct)
        => await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command(@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Users
            WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1) THEN 1 ELSE 0 END AS bit)", new { userId }, transaction, ct));

    private static bool IsMentionOf(CreateNotificationMessage message, NotificationOutboxScope scope)
        => message.Icon == ChatMentionNotification.Icon
            && message.ChatMessageId == scope.AggregateId
            && message.ConversationId is { } groupId
            && message.ActionUrl == ChatMentionNotification.ActionUrl(groupId, scope.AggregateId, scope.ProductId);

    private static async Task<bool> IsMentionedInOwnGroupAsync(DbConnection connection, DbTransaction transaction, CreateNotificationMessage message, NotificationOutboxScope scope, int userId, CancellationToken ct)
        => await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ChatMessages m
            JOIN dbo.ChatGroups g ON g.Id=m.GroupId
            WHERE m.Id=@messageId AND g.ProductId=@ProductId AND m.GroupId=@groupId AND m.UserId=@actorId
            AND EXISTS(SELECT 1 FROM dbo.ChatGroupMembers gm WHERE gm.GroupId=g.Id AND gm.UserId=@userId{connection.Dialect().ForShare("gm")})
            AND EXISTS(SELECT 1 FROM dbo.ChatMessageMentions mm WHERE mm.MessageId=m.Id AND mm.UserId=@userId)) THEN 1 ELSE 0 END AS bit)",
            new { messageId = scope.AggregateId, scope.ProductId, groupId = message.ConversationId, actorId = message.ActorUserId, userId }, transaction, ct));
}
