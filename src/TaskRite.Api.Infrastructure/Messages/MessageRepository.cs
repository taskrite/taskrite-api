using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messages;
using TaskRite.Api.Application.Messages.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Infrastructure.Messages;

public sealed class MessageRepository : IMessageRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly string _supportFilter;

    public MessageRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
        _supportFilter = SupportOperationsSettings.IsEnabled(configuration) ? " AND " + SupportOperationsAuthorization.Notification : " AND ISNULL(Icon,'')<>'support-ticket'";
        _supportFilter += " AND " + NotificationRecipientAccess.VisibleSql(_database.Dialect);
    }

    public async Task<bool> MessageBelongsToUserAsync(int messageId, int userId, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        var sql = @"
            SELECT COUNT(1)
            FROM dbo.Messages
            WHERE Message_ID = @MessageId
              AND User_ID = @UserId" + _supportFilter;

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@MessageId", messageId);
        cmd.AddParameter("@UserId", userId);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    public async Task<IReadOnlyCollection<MessageDto>> GetUserMessagesAsync(int userId, bool unreadOnly, int limit, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        var sql = $@"
            SELECT{_database.Dialect.Top("@Limit")}
                Message_ID,
                User_ID,
                Title,
                Content,
                Category,
                Is_Read,
                Created_Date,
                Action_URL,
                Icon
            FROM dbo.Messages
            WHERE User_ID = @UserId" + _supportFilter;

        if (unreadOnly)
        {
            sql += " AND Is_Read = 0";
        }

        sql += " ORDER BY Created_Date DESC" + _database.Dialect.Limit("@Limit");

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@UserId", userId);
        cmd.AddParameter("@Limit", limit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var messages = new List<MessageDto>();

        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(new MessageDto
            {
                id = reader.GetInt32(0),
                userId = reader.GetInt32(1),
                title = reader.GetString(2),
                content = reader.GetString(3),
                category = reader.GetString(4),
                isRead = reader.GetBoolean(5),
                timestamp = TurkeyTime.ToOffset(reader.GetDateTime(6)).ToString("O"),
                actionUrl = reader.IsDBNull(7) ? null : reader.GetString(7),
                icon = reader.IsDBNull(8) ? null : reader.GetString(8),
                conversationId = TryExtractConversationId(reader.IsDBNull(7) ? null : reader.GetString(7))
            });
        }

        return messages;
    }

    public async Task<int> GetUnreadCountAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        var sql = @"
            SELECT COUNT(1)
            FROM dbo.Messages
            WHERE User_ID = @UserId AND Is_Read = 0" + _supportFilter;

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@UserId", userId);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<bool> MarkAsReadAsync(int messageId, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        var sql = $@"
            UPDATE dbo.Messages
            SET Is_Read = 1, Read_Date = {TurkeySqlTime.Now}
            WHERE Message_ID = @Id";

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@Id", messageId);

        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<int> MarkAllAsReadAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        var sql = $@"
            UPDATE dbo.Messages
            SET Is_Read = 1, Read_Date = {TurkeySqlTime.Now}
            WHERE User_ID = @UserId AND Is_Read = 0" + _supportFilter;

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@UserId", userId);

        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(int messageId, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        const string sql = "DELETE FROM dbo.Messages WHERE Message_ID = @Id";

        await using var cmd = conn.CreateCommand(sql);
        cmd.AddParameter("@Id", messageId);

        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static int? TryExtractConversationId(string? actionUrl)
    {
        if (string.IsNullOrWhiteSpace(actionUrl))
            return null;

        const string token = "groupId=";
        var index = actionUrl.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return null;

        var rawValue = actionUrl[(index + token.Length)..];
        var ampIndex = rawValue.IndexOf('&');
        if (ampIndex >= 0)
        {
            rawValue = rawValue[..ampIndex];
        }

        return int.TryParse(rawValue, out var conversationId) ? conversationId : null;
    }
}


