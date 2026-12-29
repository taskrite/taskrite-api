using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>
/// Saves a notification to each recipient's inbox, then pushes it to their open clients. The inbox row is
/// authoritative: a failed save fails the delivery, a failed push does not.
/// </summary>
public sealed class NotificationDeliveryService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    ILogger<NotificationDeliveryService> logger) : INotificationDeliveryService
{
    private static readonly TimeSpan MessageLockTimeout = TimeSpan.FromSeconds(5);

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task SendNotificationAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
    {
        if (message.MessageId == Guid.Empty)
            throw new MessageDeliveryException(isPermanent: true);
        // A nonempty list is always targeted. Only an empty list with explicit ProductId broadcasts.
        var targetUserIds = message.UserIds.Where(id => id > 0).Distinct().Order().ToArray();
        var broadcast = message.ProductId > 0 && message.UserIds.Count == 0 && message.Outbox is null;
        if (targetUserIds.Length == 0 && !broadcast && message.Outbox is null)
            return;

        var icon = message.Icon ?? string.Empty;
        var actionUrl = NotificationRecipientAccess.BindProduct(message.ActionUrl, message.Outbox?.ProductId ?? message.ProductId);
        var productScope = NotificationRecipientAccess.ProductId(actionUrl);
        if (NotificationRecipientAccess.RequiresProduct(icon, actionUrl) && !productScope.HasValue)
            throw new MessageDeliveryException(isPermanent: true);

        var notification = new BoundNotification(message, icon, actionUrl, productScope);
        var saved = await SaveToInboxAsync(notification, broadcast ? null : targetUserIds, cancellationToken);
        // A committed inbox row is authoritative. Hub failure must not retry the INSERT.
        foreach (var row in saved.Rows)
        {
            try
            {
                if (saved.SupportTicketId is not null)
                    await realtime.Clients.User(row.UserId.ToString()).SendAsync("SupportNotificationsChanged", new { }, cancellationToken);
                else if (await MayStillReceiveAsync(notification, row.UserId, cancellationToken))
                    await PushAsync(notification, row, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning("FailureType={FailureType} Notification push unavailable; inbox persisted.", FailureCode.Of(ex));
            }
        }
    }

    /// <param name="targetUserIds">Null sends to everyone in the message's product.</param>
    private async Task<SavedNotification> SaveToInboxAsync(
        BoundNotification notification, int[]? targetUserIds, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
            var saved = await SaveRowsAsync(connection, transaction, notification, targetUserIds, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return saved;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (DbException ex) when (ex.IsRejectedValue())
        {
            // Text too long, a missing reference or a missing value: the same message can never be saved.
            logger.LogError("Notification persistence rejected a permanent contract violation.");
            throw new MessageDeliveryException(isPermanent: true);
        }
        catch (Exception ex)
        {
            logger.LogError("FailureType={FailureType} Notification persistence failed.", FailureCode.Of(ex));
            throw; // Direct callers and RabbitMQ must not mistake a failed SQL delivery for success.
        }
    }

    private async Task<SavedNotification> SaveRowsAsync(
        DbConnection connection, DbTransaction transaction, BoundNotification notification, int[]? targetUserIds, CancellationToken cancellationToken)
    {
        var message = notification.Message;
        if (message.Outbox is not null || NotificationOutboxStore.Enabled(configuration))
            await NotificationOutboxDeliveryRules.ValidateEnvelopeAsync(connection, transaction, message, cancellationToken);
        // Parallel deliveries of one message wait for each other: the receipts below may not exist yet.
        if (!await transaction.LockAsync("notification-inbox:" + message.MessageId.ToString("N"), MessageLockTimeout, cancellationToken))
            throw new TimeoutException("Notification persistence lock unavailable.");

        var supportTicketId = message.SupportTicketId;
        if (SupportOperationsEnabled && supportTicketId is null && notification.Icon == "ticket-reply")
        {
            supportTicketId = await FindSupportTicketAsync(connection, transaction, notification.ActionUrl, cancellationToken);
            if (supportTicketId is null)
                return new SavedNotification([], null);
        }

        var recipients = targetUserIds
            ?? await NotificationRecipientAccess.BroadcastRecipientsAsync(connection, transaction, message.ProductId, cancellationToken);
        var rows = new List<InboxRow>();
        foreach (var recipient in recipients)
        {
            // The row and its receipt commit together, so a redelivered message is not saved twice.
            var receipt = "notification.inbox.v1:user:" + recipient;
            if (!await MayReceiveAsync(connection, transaction, notification, supportTicketId, recipient, receipt, cancellationToken))
                continue;
            var id = await InsertRowAsync(connection, transaction, notification, supportTicketId, recipient, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO Messaging.ProcessedMessages (MessageId,MessageType,ProcessedAtUtc) VALUES (@envelopeId,@receipt,SYSUTCDATETIME())",
                new { envelopeId = message.MessageId, receipt }, transaction, cancellationToken: cancellationToken));
            rows.Add(new InboxRow(recipient, id));
        }
        return new SavedNotification(rows, supportTicketId);
    }

    private bool SupportOperationsEnabled => SupportOperationsSettings.IsEnabled(configuration);

    private static Task<int?> FindSupportTicketAsync(
        DbConnection connection, DbTransaction transaction, string safeActionUrl, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT ID FROM dbo.Support_Tickets_Interactive WHERE @safeActionUrl=CONCAT('/crm/support-tickets/',ID,'?productId=',Product_ID) AND Is_Deleted=0" + connection.Dialect().ForShare(),
            new { safeActionUrl }, transaction, cancellationToken: cancellationToken));

    private async Task<bool> MayReceiveAsync(
        DbConnection connection,
        DbTransaction transaction,
        BoundNotification notification,
        int? supportTicketId,
        int recipient,
        string receipt,
        CancellationToken cancellationToken)
    {
        var message = notification.Message;
        if (notification.ProductScope is int productId
            && !await NotificationRecipientAccess.AllowedAsync(connection, transaction, productId, recipient, cancellationToken))
            return false;
        var alreadySaved = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM Messaging.ProcessedMessages WHERE MessageId=@envelopeId AND MessageType=@receipt",
            new { envelopeId = message.MessageId, receipt }, transaction, cancellationToken: cancellationToken)) != 0;
        if (alreadySaved)
            return false;
        if (message.Outbox is not null
            && !await NotificationOutboxDeliveryRules.RecipientAllowedAsync(connection, transaction, message, recipient, cancellationToken))
            return false;
        if (!await PersonalWorkNotifications.CanDeliverAsync(connection, recipient, notification.Icon, notification.ActionUrl, transaction))
            return false;
        return supportTicketId is not int ticketId
            || await MayReadSupportTicketAsync(connection, transaction, message, ticketId, recipient, cancellationToken);
    }

    private async Task<bool> MayReadSupportTicketAsync(
        DbConnection connection, DbTransaction transaction, CreateNotificationMessage message, int supportTicket, int recipient, CancellationToken cancellationToken)
    {
        if (!SupportOperationsEnabled)
            return false;
        var productId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT Product_ID FROM dbo.Support_Tickets WHERE ID=@supportTicket",
            new { supportTicket }, transaction, cancellationToken: cancellationToken));
        if (!productId.HasValue || (message.Outbox is not null && productId != message.Outbox.ProductId))
            return false;
        return await SupportOperationsAuthorization.CanRead(connection, transaction, productId.Value, supportTicket, recipient, cancellationToken);
    }

    private static Task<int> InsertRowAsync(
        DbConnection connection, DbTransaction transaction, BoundNotification notification, int? supportTicketId, int recipient, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "INSERT INTO dbo.Messages (User_ID,Title,Content,Category,Action_URL,Icon,SupportTicketId,Created_Date) VALUES (@recipient,@title,@content,@category,@safeActionUrl,@safeIcon,@support,@createdAt)"
                + connection.Dialect().ReturnIdentity("Message_ID"),
            new
            {
                recipient,
                title = notification.Message.Title,
                content = notification.Message.Content,
                category = notification.Message.Category,
                safeActionUrl = notification.ActionUrl,
                safeIcon = notification.Icon,
                support = supportTicketId,
                createdAt = TurkeyTime.Now
            },
            transaction, cancellationToken: cancellationToken));

    /// <summary>
    /// Checks product notifications again after the inbox commit. The SQL locks are released before entering
    /// SignalR's revocation gate; the lifetime manager performs the final gated check.
    /// </summary>
    private async Task<bool> MayStillReceiveAsync(BoundNotification notification, int userId, CancellationToken cancellationToken)
    {
        if (notification.ProductScope is not int productId)
            return true;
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        if (!await NotificationRecipientAccess.AllowedAsync(connection, transaction, productId, userId, cancellationToken))
            return false;
        if (!await PersonalWorkNotifications.CanDeliverAsync(connection, userId, notification.Icon, notification.ActionUrl, transaction))
            return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task PushAsync(BoundNotification notification, InboxRow row, CancellationToken cancellationToken)
    {
        var message = notification.Message;
        return realtime.Clients.User(row.UserId.ToString()).SendAsync("ReceiveNotification", new NotificationDto
        {
            Id = row.Id,
            Title = message.Title,
            Content = message.Content,
            Category = message.Category,
            Icon = notification.Icon,
            ActionUrl = notification.ActionUrl,
            Timestamp = TurkeyTime.Now,
            ActorUserId = message.ActorUserId,
            ActorUsername = message.ActorUsername,
            ActorDisplayName = message.ActorDisplayName,
            ActorAvatarUrl = message.ActorAvatarUrl,
            ConversationId = message.ConversationId,
            MessageId = message.ChatMessageId
        }, cancellationToken);
    }

    /// <summary>A message whose action URL names the product that limits who may see it.</summary>
    private sealed record BoundNotification(CreateNotificationMessage Message, string Icon, string ActionUrl, int? ProductScope);

    private sealed record InboxRow(int UserId, int Id);

    private sealed record SavedNotification(IReadOnlyList<InboxRow> Rows, int? SupportTicketId);
}
