using System.Data.Common;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>Saves the message that refers to a shared task or support ticket.</summary>
internal static class ChatShareMessages
{
    /// <summary>
    /// The conversation is locked before the message gets its number: marking a conversation as read waits for
    /// messages that are on their way, see <see cref="ChatQueryRepository.MarkGroupMessagesReadAsync"/>.
    /// </summary>
    public static string InsertSql(SqlDialect dialect) => $@"
            INSERT INTO dbo.ChatMessages (GroupId, UserId, Message, SentAt)
            SELECT g.Id, @UserId, @Message, @SentAt FROM dbo.ChatGroups g WHERE g.Id = @GroupId{dialect.ForShare()}";

    public static async Task InsertAsync(DbConnection connection, int groupId, int userId, string content)
    {
        await using var command = connection.CreateCommand(InsertSql(connection.Dialect()));
        command.AddParameter("@GroupId", groupId);
        command.AddParameter("@UserId", userId);
        command.AddParameter("@Message", content);
        command.AddParameter("@SentAt", TurkeyTime.Now);
        await command.ExecuteNonQueryAsync();
    }
}
