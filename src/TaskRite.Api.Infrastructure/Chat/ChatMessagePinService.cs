using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatMessagePinService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IWorkItemAccessService workItemAccess) : IChatMessagePinService
{
    /// <summary>Keeps the pinned bar meaningful: beyond this, unpin something first.</summary>
    public const int MaxPinnedMessages = 50;

    private static readonly TimeSpan PinLockTimeout = TimeSpan.FromSeconds(10);

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<List<PinnedMessageResponse>>> GetPinnedMessagesAsync(
        ChatCaller caller, int groupId, CancellationToken cancellationToken)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (groupId <= 0 || !await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.NotFound("Chat not found.");

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PinnedMessageRow>(new CommandDefinition($@"
                SELECT{_database.Dialect.Top("@MaxPinnedMessages")}p.MessageId, p.GroupId, m.Message, m.UserId, u.Username, u.Name, u.Surname, m.SentAt,
                    p.PinnedBy, pu.Name AS PinnedByName, pu.Surname AS PinnedBySurname, pu.Username AS PinnedByUsername, p.PinnedAt
                FROM dbo.ChatMessagePins p
                INNER JOIN dbo.ChatMessages m ON m.Id = p.MessageId AND m.GroupId = p.GroupId
                INNER JOIN dbo.Users u ON u.ID = m.UserId
                INNER JOIN dbo.Users pu ON pu.ID = p.PinnedBy
                WHERE p.GroupId = @groupId AND m.DeletedAt IS NULL
                ORDER BY p.PinnedAt DESC, p.MessageId DESC{_database.Dialect.Limit("@MaxPinnedMessages")}",
            new { groupId, MaxPinnedMessages }, cancellationToken: cancellationToken));
        return rows.Select(ToResponse).ToList();
    }

    public async Task<ChatResult<MessagePinChange>> PinAsync(ChatCaller caller, int messageId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        var target = await FindTargetAsync(connection, caller, messageId, cancellationToken);
        if (target.Error is { } error)
            return error;

        var message = target.Value!;
        if (message.DeletedAt.HasValue)
            return ChatError.Conflict("A deleted message cannot be pinned.");
        if (GroupActivityContent.IsReserved(message.Message))
            return ChatError.Invalid("This message cannot be pinned.");

        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        // The limit counts rows that may not exist yet, so pinning in one conversation happens one after the other.
        if (!await transaction.LockAsync($"TaskRite:ChatMessagePins:{message.GroupId}", PinLockTimeout, cancellationToken))
            throw new TimeoutException("The pinned messages are busy.");
        var hint = connection.Dialect().Hint("UPDLOCK,HOLDLOCK");
        var alreadyPinned = await connection.ExecuteScalarAsync<int>(
            $"SELECT COUNT(1) FROM dbo.ChatMessagePins{hint}WHERE MessageId=@messageId", new { messageId }, transaction) > 0;
        if (!alreadyPinned)
        {
            var pinnedCount = await connection.ExecuteScalarAsync<int>(
                $"SELECT COUNT(1) FROM dbo.ChatMessagePins{hint}WHERE GroupId=@groupId", new { groupId = message.GroupId }, transaction);
            if (pinnedCount >= MaxPinnedMessages)
            {
                await transaction.RollbackAsync();
                return ChatError.Conflict($"At most {MaxPinnedMessages} messages can be pinned in a chat. Unpin one first.");
            }
            await connection.ExecuteAsync(
                "INSERT INTO dbo.ChatMessagePins (MessageId, GroupId, PinnedBy, PinnedAt) VALUES (@messageId, @groupId, @userId, @now)",
                new { messageId, groupId = message.GroupId, userId = caller.UserId, now = TurkeyTime.Now }, transaction);
        }
        await transaction.CommitAsync();

        return await PublishAsync(new MessagePinChange(message.GroupId, messageId.ToString(), Pinned: true, caller.UserId));
    }

    public async Task<ChatResult<MessagePinChange>> UnpinAsync(ChatCaller caller, int messageId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        var target = await FindTargetAsync(connection, caller, messageId, cancellationToken);
        if (target.Error is { } error)
            return error;

        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessagePins WHERE MessageId=@messageId", new { messageId });
        return await PublishAsync(new MessagePinChange(target.Value!.GroupId, messageId.ToString(), Pinned: false, caller.UserId));
    }

    /// <summary>Opens the connection and reads the message, when the caller may change its pin.</summary>
    private async Task<ChatResult<PinTargetRow>> FindTargetAsync(
        DbConnection connection, ChatCaller caller, int messageId, CancellationToken cancellationToken)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (messageId <= 0)
            return ChatError.Invalid("No message selected.");

        await connection.OpenAsync(cancellationToken);
        var message = await connection.QuerySingleOrDefaultAsync<PinTargetRow>(
            "SELECT GroupId, Message, DeletedAt FROM dbo.ChatMessages WHERE Id=@messageId", new { messageId });
        // Not found and a conversation the caller cannot open look the same from outside.
        if (message is null || !await workItemAccess.CanAccessChatGroupAsync(message.GroupId, caller.UserId))
            return ChatError.NotFound("Message not found.");
        return message;
    }

    private async Task<MessagePinChange> PublishAsync(MessagePinChange change)
    {
        await realtime.PublishPinnedMessagesChangedAsync(change);
        return change;
    }

    private static PinnedMessageResponse ToResponse(PinnedMessageRow row) => new(
        row.MessageId.ToString(),
        row.GroupId,
        TaskShareContent.ReferenceOnly(row.Message),
        row.UserId,
        row.Username,
        row.Name,
        row.Surname,
        row.SentAt,
        row.PinnedBy,
        PinnedByDisplayName(row),
        row.PinnedAt);

    private static string PinnedByDisplayName(PinnedMessageRow row)
    {
        var fullName = string.Join(' ', new[] { row.PinnedByName, row.PinnedBySurname }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return fullName.Length > 0 ? fullName : row.PinnedByUsername;
    }

    private sealed class PinTargetRow
    {
        public int GroupId { get; set; }
        public string Message { get; set; } = "";
        public DateTime? DeletedAt { get; set; }
    }

    private sealed class PinnedMessageRow
    {
        public int MessageId { get; set; }
        public int GroupId { get; set; }
        public string Message { get; set; } = "";
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string? Name { get; set; }
        public string? Surname { get; set; }
        public DateTime SentAt { get; set; }
        public int PinnedBy { get; set; }
        public string? PinnedByName { get; set; }
        public string? PinnedBySurname { get; set; }
        public string PinnedByUsername { get; set; } = "";
        public DateTime PinnedAt { get; set; }
    }
}
