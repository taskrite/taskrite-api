using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatReactionRepository : IChatReactionRepository
{
    // Compared byte by byte: many collations treat every emoji they do not know as the same character.
    private const string SameReaction = "MessageId = @messageId AND UserId = @userId AND Emoji = @emoji COLLATE Latin1_General_BIN2";

    private readonly TaskRiteDatabase _database;

    public ChatReactionRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyList<ChatReactionSummaryRow>> GetReactionSummariesAsync(
        IReadOnlyCollection<int> messageIds,
        int currentUserId,
        CancellationToken cancellationToken = default)
    {
        if (messageIds.Count == 0)
        {
            return Array.Empty<ChatReactionSummaryRow>();
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();

        var parameterNames = new List<string>();
        var index = 0;
        foreach (var messageId in messageIds.Distinct())
        {
            var parameterName = $"@MessageId{index++}";
            parameterNames.Add(parameterName);
            command.AddParameter(parameterName, messageId);
        }

        // The IN list is made only from internally generated parameter names; values are bound above.
        // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        command.CommandText = $@"
            SELECT
                r.MessageId,
                r.Emoji,
                r.UserId,
                u.Username
            FROM dbo.ChatMessageReactions r
            INNER JOIN dbo.Users u ON u.ID = r.UserId
            WHERE r.MessageId IN ({string.Join(", ", parameterNames)})
            ORDER BY r.MessageId, r.Emoji, r.CreatedAt";

        var rows = new List<ChatReactionSummaryRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ChatReactionSummaryRow(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3)));
        }

        return rows;
    }

    public async Task<ChatReactionToggleResult> ToggleReactionAsync(
        int messageId,
        int userId,
        string emoji,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var groupId = await LockMessageAsync(connection, transaction, messageId, cancellationToken);
        var reaction = new { messageId, userId, emoji };
        // Deleting first also clears duplicates that an older version stored.
        var removed = await connection.ExecuteAsync(new CommandDefinition(
            $"DELETE FROM dbo.ChatMessageReactions WHERE {SameReaction}", reaction, transaction, cancellationToken: cancellationToken));
        var wasAdded = removed == 0;
        if (wasAdded)
        {
            await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO dbo.ChatMessageReactions (MessageId, UserId, Emoji, CreatedAt)
                VALUES (@messageId, @userId, @emoji, {TurkeySqlTime.Now})",
                reaction, transaction, cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
        return new ChatReactionToggleResult(wasAdded, groupId);
    }

    /// <summary>Holds the message until the transaction ends, so toggles of one message run one after the other.</summary>
    /// <returns>The conversation of the message.</returns>
    private static Task<int?> LockMessageAsync(DbConnection connection, DbTransaction transaction, int messageId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT GroupId FROM dbo.ChatMessages{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE Id = @messageId{connection.Dialect().ForUpdate()}",
            new { messageId }, transaction, cancellationToken: cancellationToken));

    public async Task<IReadOnlyList<ChatReactionDetailRow>> GetMessageReactionsAsync(
        int messageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand(@"
            SELECT
                r.Emoji,
                u.Username,
                u.ID AS UserId,
                r.CreatedAt
            FROM dbo.ChatMessageReactions r
            INNER JOIN dbo.Users u ON u.ID = r.UserId
            WHERE r.MessageId = @MessageId
            ORDER BY r.CreatedAt ASC");
        command.AddParameter("@MessageId", messageId);

        var rows = new List<ChatReactionDetailRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ChatReactionDetailRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetDateTime(3)));
        }

        return rows;
    }

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
