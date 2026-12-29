using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>
/// Message history, and edit/delete of the caller's own messages. Only plain text messages can be changed:
/// shared tasks/tickets and group activity entries are structured content the server owns. A deleted message
/// keeps its row (replies, reads and order stay intact) but its text is cleared and never served again.
/// </summary>
public sealed class ChatMessageService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IWorkItemAccessService workItemAccess,
    IChatReactionRepository reactions) : IChatMessageService
{
    private const int MaxMessageLength = 500;
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 100;
    private const string MessageNotFound = "Message not found.";
    private const string ContentNotEditable = "This content cannot be edited.";

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<ChatMessagePage>> GetMessagesAsync(ChatCaller caller, int groupId, int? beforeMessageId, int pageSize)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.Forbidden;
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        // One message more than the page tells whether older messages remain.
        var newestFirst = await ReadNewestFirstAsync(connection, groupId, caller.UserId, beforeMessageId, pageSize + 1);
        await ChatMessageReader.ApplyLifecycleAsync(connection, newestFirst);
        await ChatMessageReader.ApplyThreadOnlyAsync(connection, newestFirst);

        var hasMore = newestFirst.Count > pageSize;
        var messages = newestFirst.Take(pageSize).OrderBy(message => Convert.ToInt32(message.id)).ToList();
        if (messages.Count == 0)
            return new ChatMessagePage(messages, hasMore, null, null, pageSize);

        await AddReactionsAsync(messages, caller.UserId);
        return new ChatMessagePage(
            messages, hasMore, Convert.ToInt32(messages[0].id), Convert.ToInt32(messages[^1].id), pageSize);
    }

    private static async Task<List<ChatMessageResponseDto>> ReadNewestFirstAsync(
        DbConnection connection, int groupId, int userId, int? beforeMessageId, int count)
    {
        var dialect = connection.Dialect();
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
                SELECT{dialect.Top("@PageSizePlusOne")}
                    m.Id,
                    m.GroupId,
                    m.UserId,
                    u.Username,
                    m.Message,
                    m.SentAt,
                    rm.Id AS ReplyToMessageId,
                    rm.Message AS ReplyToMessage,
                    ru.Username AS ReplyToUsername,
                    up.Name,
                    up.Surname,
                    up.AvatarUrl,
                    rup.Name AS ReplyToName,
                    rup.Surname AS ReplyToSurname,
                    rup.AvatarUrl AS ReplyToAvatarUrl,
                    CASE
                        WHEN m.UserId = @userId THEN
                            CASE
                                WHEN EXISTS (
                                    SELECT 1
                                    FROM ChatMessageReads r
                                    WHERE r.ChatMessageId = m.Id
                                        AND r.UserId <> @userId
                                ) THEN 1
                                ELSE 0
                            END
                        ELSE 0
                    END AS IsRead,
                    CASE
                        WHEN m.UserId = @userId THEN (
                            SELECT CAST(COUNT(DISTINCT r.UserId) AS int)
                            FROM ChatMessageReads r
                            WHERE r.ChatMessageId = m.Id
                                AND r.UserId <> @userId)
                        ELSE 0
                    END AS ReadCount
                FROM ChatMessages m
                INNER JOIN Users u ON u.ID = m.UserId
                LEFT JOIN ChatMessages rm ON rm.Id = m.ReplyToMessageId AND rm.GroupId = m.GroupId
                LEFT JOIN Users ru ON ru.ID = rm.UserId
                LEFT JOIN User_Profiles rup ON rup.USER_ID = ru.ID
                LEFT JOIN User_Profiles up ON up.USER_ID = u.ID
                WHERE m.GroupId = @groupId
                  AND (CAST(@BeforeMessageId AS int) IS NULL OR m.Id < CAST(@BeforeMessageId AS int))
                ORDER BY m.Id DESC{dialect.Limit("@PageSizePlusOne")}";
        command.AddParameter("@groupId", groupId);
        command.AddParameter("@userId", userId);
        command.AddParameter("@BeforeMessageId", (object?)beforeMessageId ?? DBNull.Value);
        command.AddParameter("@PageSizePlusOne", count);

        var messages = new List<ChatMessageResponseDto>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            messages.Add(new ChatMessageResponseDto
            {
                id = reader.GetInt32(0).ToString(),
                groupId = reader.GetInt32(1),
                userId = reader.GetInt32(2),
                username = reader.GetString(3),
                name = reader.StringOrNull(9),
                surname = reader.StringOrNull(10),
                avatarUrl = reader.StringOrNull(11),
                message = TaskShareContent.ReferenceOnly(reader.GetString(4))!,
                sentAt = reader.GetDateTime(5),
                replyToMessageId = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                replyToMessage = TaskShareContent.ReferenceOnly(reader.StringOrNull(7)),
                replyToUsername = reader.StringOrNull(8),
                replyToName = reader.StringOrNull(12),
                replyToSurname = reader.StringOrNull(13),
                replyToAvatarUrl = reader.StringOrNull(14),
                isRead = Convert.ToBoolean(reader.GetInt32(15)),
                readCount = reader.GetInt32(16)
            });
        }
        return messages;
    }

    private async Task AddReactionsAsync(IReadOnlyCollection<ChatMessageResponseDto> messages, int userId)
    {
        var messageIds = messages.Select(message => Convert.ToInt32(message.id)).ToList();
        var rowsByMessage = (await reactions.GetReactionSummariesAsync(messageIds, userId)).ToLookup(row => row.MessageId);
        foreach (var message in messages)
        {
            message.reactions = rowsByMessage[Convert.ToInt32(message.id)]
                .GroupBy(row => row.Emoji)
                .Select(emoji => new ReactionSummaryDto
                {
                    emoji = emoji.Key,
                    count = emoji.Count(),
                    users = emoji.Select(row => row.Username).ToList(),
                    hasReacted = emoji.Any(row => row.UserId == userId)
                })
                .ToList();
        }
    }

    public async Task<ChatResult<ChatMessageChange>> EditAsync(ChatCaller caller, int messageId, EditChatMessageDto dto)
    {
        var text = dto?.Message?.Trim() ?? string.Empty;
        if (messageId <= 0 || text.Length == 0)
            return ChatError.Invalid("The message cannot be empty.");
        if (text.Length > MaxMessageLength)
            return ChatError.Invalid($"A message can be at most {MaxMessageLength} characters.");
        if (IsStructuredContent(text))
            return ChatError.Invalid(ContentNotEditable);
        if (caller.UserId == 0)
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        var target = await FindChangeableMessageAsync(connection, messageId, caller.UserId);
        if (target.Error is { } error)
            return error;

        var groupId = target.Value;
        var now = TurkeyTime.Now;
        await using var transaction = await connection.BeginTransactionAsync();
        var updatedRows = await connection.ExecuteAsync(
            "UPDATE dbo.ChatMessages SET Message=@text, EditedAt=@now WHERE Id=@messageId AND UserId=@userId AND DeletedAt IS NULL",
            new { messageId, userId = caller.UserId, now, text }, transaction);
        if (updatedRows != 1)
        {
            await transaction.RollbackAsync();
            return ChangedMeanwhile();
        }
        await transaction.CommitAsync();

        return await PublishChangeAsync(new ChatMessageChange(messageId.ToString(), groupId, text, EditedAt: now, DeletedAt: null));
    }

    public async Task<ChatResult<ChatMessageChange>> DeleteAsync(ChatCaller caller, int messageId)
    {
        if (messageId <= 0)
            return ChatError.Invalid("No message selected.");
        if (caller.UserId == 0)
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        var target = await FindChangeableMessageAsync(connection, messageId, caller.UserId);
        if (target.Error is { } error)
            return error;

        var groupId = target.Value;
        var now = TurkeyTime.Now;
        await using var transaction = await connection.BeginTransactionAsync();
        var updatedRows = await connection.ExecuteAsync(
            "UPDATE dbo.ChatMessages SET Message='', DeletedAt=@now WHERE Id=@messageId AND UserId=@userId AND DeletedAt IS NULL",
            new { messageId, userId = caller.UserId, now }, transaction);
        if (updatedRows != 1)
        {
            await transaction.RollbackAsync();
            return ChangedMeanwhile();
        }
        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessageReactions WHERE MessageId=@messageId", new { messageId }, transaction);
        // A deleted message leaves the pinned bar too.
        var unpinned = await connection.ExecuteAsync("DELETE FROM dbo.ChatMessagePins WHERE MessageId=@messageId", new { messageId }, transaction) > 0;
        await transaction.CommitAsync();

        if (unpinned)
            await realtime.PublishPinnedMessagesChangedAsync(new MessagePinChange(groupId, messageId.ToString(), Pinned: false, caller.UserId));
        return await PublishChangeAsync(new ChatMessageChange(messageId.ToString(), groupId, string.Empty, EditedAt: null, DeletedAt: now));
    }

    /// <summary>Returns the conversation of a message the caller may edit or delete.</summary>
    private async Task<ChatResult<int>> FindChangeableMessageAsync(DbConnection connection, int messageId, int userId)
    {
        var message = await connection.QuerySingleOrDefaultAsync<OwnMessageRow>(
            "SELECT GroupId, UserId, Message, DeletedAt FROM dbo.ChatMessages WHERE Id=@messageId", new { messageId });
        // Not found, someone else's message and a group the caller left all look the same from outside.
        if (message is null || message.UserId != userId || !await workItemAccess.CanAccessChatGroupAsync(message.GroupId, userId))
            return ChatError.NotFound(MessageNotFound);
        if (message.DeletedAt.HasValue)
            return ChatError.Conflict("The message was deleted.");
        if (IsStructuredContent(message.Message))
            return ChatError.Invalid(ContentNotEditable);
        return message.GroupId;
    }

    private async Task<ChatMessageChange> PublishChangeAsync(ChatMessageChange change)
    {
        try
        {
            await realtime.Conversation(change.GroupId).SendAsync("MessageUpdated", change);
        }
        catch { /* the change is committed; other members see it on their next load */ }
        return change;
    }

    private static ChatError ChangedMeanwhile() => ChatError.Conflict("The message changed in the meantime. Reload the page.");

    private static bool IsStructuredContent(string message) => message.TrimStart().StartsWith('{');

    private sealed class OwnMessageRow
    {
        public int GroupId { get; set; }
        public int UserId { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTime? DeletedAt { get; set; }
    }
}
