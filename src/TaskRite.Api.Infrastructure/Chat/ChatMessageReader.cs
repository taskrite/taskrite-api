using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>Reads a single message and completes messages with their edited, deleted and thread state.</summary>
internal static class ChatMessageReader
{
    public static async Task<ChatMessageResponseDto?> FindAsync(
        DbConnection connection, int messageId, int currentUserId, string? clientMessageId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
                SELECT
                    m.Id,
                    m.GroupId,
                    m.UserId,
                    u.Username,
                    up.Name,
                    up.Surname,
                    up.AvatarUrl,
                    m.Message,
                    m.SentAt,
                    rm.Id AS ReplyToMessageId,
                    rm.Message AS ReplyToMessage,
                    ru.Username AS ReplyToUsername,
                    rup.Name AS ReplyToName,
                    rup.Surname AS ReplyToSurname,
                    rup.AvatarUrl AS ReplyToAvatarUrl,
                    CASE
                        WHEN m.UserId = @CurrentUserId THEN
                            CASE
                                WHEN EXISTS (
                                    SELECT 1
                                    FROM ChatMessageReads r
                                    WHERE r.ChatMessageId = m.Id
                                      AND r.UserId <> @CurrentUserId
                                ) THEN 1
                                ELSE 0
                            END
                        ELSE 0
                    END AS IsRead
                FROM ChatMessages m
                INNER JOIN Users u ON u.ID = m.UserId
                LEFT JOIN User_Profiles up ON up.USER_ID = u.ID
                LEFT JOIN ChatMessages rm ON rm.Id = m.ReplyToMessageId AND rm.GroupId = m.GroupId
                LEFT JOIN Users ru ON ru.ID = rm.UserId
                LEFT JOIN User_Profiles rup ON rup.USER_ID = ru.ID
                WHERE m.Id = @MessageId";
        command.AddParameter("@MessageId", messageId);
        command.AddParameter("@CurrentUserId", currentUserId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        return new ChatMessageResponseDto
        {
            id = reader.GetInt32(0).ToString(),
            groupId = reader.GetInt32(1),
            userId = reader.GetInt32(2),
            username = reader.GetString(3),
            name = reader.StringOrNull(4),
            surname = reader.StringOrNull(5),
            avatarUrl = reader.StringOrNull(6),
            message = TaskShareContent.ReferenceOnly(reader.GetString(7))!,
            sentAt = reader.GetDateTime(8),
            clientMessageId = clientMessageId,
            replyToMessageId = reader.IsDBNull(9) ? null : reader.GetInt32(9),
            replyToMessage = TaskShareContent.ReferenceOnly(reader.StringOrNull(10)),
            replyToUsername = reader.StringOrNull(11),
            replyToName = reader.StringOrNull(12),
            replyToSurname = reader.StringOrNull(13),
            replyToAvatarUrl = reader.StringOrNull(14),
            isRead = Convert.ToBoolean(reader.GetInt32(15))
        };
    }

    /// <summary>Adds edited/deleted state to a page of messages and blanks deleted text (including quoted replies).</summary>
    public static async Task ApplyLifecycleAsync(DbConnection connection, IReadOnlyCollection<ChatMessageResponseDto> messages)
    {
        if (messages.Count == 0)
            return;
        var ids = messages.Select(message => Convert.ToInt32(message.id))
            .Concat(messages.Where(message => message.replyToMessageId.HasValue).Select(message => message.replyToMessageId!.Value))
            .Distinct().ToArray();
        var states = (await connection.QueryAsync<(int Id, DateTime? EditedAt, DateTime? DeletedAt)>(
                "SELECT Id, EditedAt, DeletedAt FROM dbo.ChatMessages WHERE Id IN @ids AND (EditedAt IS NOT NULL OR DeletedAt IS NOT NULL)",
                new { ids }))
            .ToDictionary(row => row.Id);
        foreach (var message in messages)
        {
            if (states.TryGetValue(Convert.ToInt32(message.id), out var state))
            {
                message.editedAt = state.EditedAt;
                message.deletedAt = state.DeletedAt;
                if (state.DeletedAt.HasValue)
                    message.message = string.Empty;
            }
            if (message.replyToMessageId is int replyId && states.TryGetValue(replyId, out var reply) && reply.DeletedAt.HasValue)
                message.replyToMessage = string.Empty;
        }
    }

    /// <summary>Marks the replies that were written in a thread without being sent to the conversation.</summary>
    public static async Task ApplyThreadOnlyAsync(DbConnection connection, IReadOnlyCollection<ChatMessageResponseDto> messages)
    {
        var ids = messages.Where(message => message.replyToMessageId.HasValue).Select(message => Convert.ToInt32(message.id)).ToArray();
        if (ids.Length == 0)
            return;
        var threadOnlyIds = (await connection.QueryAsync<int>(
            "SELECT Id FROM dbo.ChatMessages WHERE Id IN @ids AND ThreadOnly=1", new { ids })).ToHashSet();
        foreach (var message in messages)
            message.threadOnly = threadOnlyIds.Contains(Convert.ToInt32(message.id));
    }

    public static string? StringOrNull(this DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
