using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatPollRepository : IChatPollRepository
{
    private readonly TaskRiteDatabase _database;

    public ChatPollRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<ChatPollProjection> CreatePollAsync(int groupId, int createdBy, string question, IReadOnlyList<string> options, DateTime? expiresAt = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $@"
            INSERT INTO dbo.ChatPolls (GroupId, CreatedBy, Question, CreatedAt, ExpiresAt, IsActive)
            {connection.Dialect().Output("INSERTED.Id, INSERTED.CreatedAt")}
            VALUES (@GroupId, @CreatedBy, @Question, {TurkeySqlTime.Now}, @ExpiresAt, 1){connection.Dialect().Returning("Id, CreatedAt")}";
        command.AddParameter("@GroupId", groupId);
        command.AddParameter("@CreatedBy", createdBy);
        command.AddParameter("@Question", question);
        command.AddParameter("@ExpiresAt", expiresAt.HasValue ? expiresAt.Value : DBNull.Value);

        int pollId;
        DateTime createdAt;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("Chat poll insert did not return a row.");
            }

            pollId = reader.GetInt32(0);
            createdAt = reader.GetDateTime(1);
        }

        var createdOptions = new List<ChatPollOptionProjection>();
        for (var index = 0; index < options.Count; index++)
        {
            await using var optionCommand = connection.CreateCommand();
            optionCommand.Transaction = transaction;
            optionCommand.CommandText = $@"
                INSERT INTO dbo.ChatPollOptions (PollId, OptionText, DisplayOrder)
                VALUES (@PollId, @OptionText, @DisplayOrder){connection.Dialect().ReturnIdentity()}";
            optionCommand.AddParameter("@PollId", pollId);
            optionCommand.AddParameter("@OptionText", options[index]);
            optionCommand.AddParameter("@DisplayOrder", index);
            var optionId = Convert.ToInt32(await optionCommand.ExecuteScalarAsync(cancellationToken));
            createdOptions.Add(new ChatPollOptionProjection(optionId, options[index], index, 0, false));
        }

        await transaction.CommitAsync(cancellationToken);

        return new ChatPollProjection(
            pollId,
            groupId,
            question,
            createdBy,
            "",
            createdAt,
            expiresAt,
            createdOptions,
            0);
    }

    public async Task<int?> GetPollGroupIdAsync(int pollId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand("SELECT GroupId FROM dbo.ChatPolls WHERE Id = @PollId AND IsActive = 1");
        command.AddParameter("@PollId", pollId);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result == null || result == DBNull.Value ? null : Convert.ToInt32(result);
    }

    public async Task<ChatPollProjection?> GetPollAsync(int pollId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand(@"
            SELECT
                p.Id,
                p.GroupId,
                p.Question,
                p.CreatedBy,
                u.Username AS CreatedByUsername,
                p.CreatedAt,
                p.ExpiresAt,
                po.Id AS OptionId,
                po.OptionText,
                po.DisplayOrder,
                CAST(COUNT(DISTINCT pv.Id) AS int) AS VoteCount,
                CASE WHEN EXISTS (
                    SELECT 1
                    FROM dbo.ChatPollVotes userVote
                    WHERE userVote.PollId = @PollId
                      AND userVote.OptionId = po.Id
                      AND userVote.UserId = @CurrentUserId
                ) THEN 1 ELSE 0 END AS HasUserVoted,
                (SELECT CAST(COUNT(1) AS int) FROM dbo.ChatPollVotes tv WHERE tv.PollId = p.Id) AS TotalVotes
            FROM dbo.ChatPolls p
            INNER JOIN dbo.ChatPollOptions po ON po.PollId = p.Id
            INNER JOIN dbo.Users u ON u.ID = p.CreatedBy
            LEFT JOIN dbo.ChatPollVotes pv ON pv.OptionId = po.Id
            WHERE p.Id = @PollId
              AND p.IsActive = 1
            GROUP BY p.Id, p.GroupId, p.Question, p.CreatedBy, u.Username, p.CreatedAt, p.ExpiresAt,
                     po.Id, po.OptionText, po.DisplayOrder
            ORDER BY po.DisplayOrder");
        command.AddParameter("@PollId", pollId);
        command.AddParameter("@CurrentUserId", currentUserId);

        ChatPollProjection? poll = null;
        var options = new List<ChatPollOptionProjection>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            poll ??= new ChatPollProjection(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                options,
                reader.IsDBNull(12) ? 0 : reader.GetInt32(12));

            options.Add(new ChatPollOptionProjection(
                reader.GetInt32(7),
                reader.GetString(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt32(11) == 1));
        }

        return poll;
    }

    public async Task<IReadOnlyList<ChatPollSummary>> GetGroupPollsAsync(int groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            SELECT{_database.Dialect.Top("5")}
                p.Id,
                p.Question,
                u.Username AS CreatedBy,
                p.CreatedAt,
                CAST(COUNT(DISTINCT pv.Id) AS int) AS TotalVotes
            FROM dbo.ChatPolls p
            INNER JOIN dbo.Users u ON u.ID = p.CreatedBy
            LEFT JOIN dbo.ChatPollVotes pv ON pv.PollId = p.Id
            WHERE p.GroupId = @GroupId
              AND p.IsActive = 1
            GROUP BY p.Id, p.Question, u.Username, p.CreatedAt
            ORDER BY p.CreatedAt DESC{_database.Dialect.Limit("5")}");
        command.AddParameter("@GroupId", groupId);

        var polls = new List<ChatPollSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            polls.Add(new ChatPollSummary(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDateTime(3),
                reader.GetInt32(4)));
        }

        return polls;
    }

    public async Task<ChatPollVoteResult> AddVoteAsync(int pollId, int optionId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var poll = await LockPollAsync(connection, transaction, pollId, cancellationToken);
        if (await FindVoteErrorAsync(connection, transaction, poll, pollId, optionId, userId, cancellationToken) is { } error)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new ChatPollVoteResult(pollId, poll?.GroupId ?? 0, optionId, 0, 0, false, error);
        }

        await using var insertCommand = connection.CreateCommand();
        insertCommand.Transaction = transaction;
        insertCommand.CommandText = $@"
            INSERT INTO dbo.ChatPollVotes (PollId, OptionId, UserId, VotedAt)
            VALUES (@PollId, @OptionId, @UserId, {TurkeySqlTime.Now})";
        insertCommand.AddParameter("@PollId", pollId);
        insertCommand.AddParameter("@OptionId", optionId);
        insertCommand.AddParameter("@UserId", userId);
        await insertCommand.ExecuteNonQueryAsync(cancellationToken);

        var counts = await GetVoteCountsAsync(connection, transaction, pollId, optionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ChatPollVoteResult(pollId, poll!.GroupId, optionId, counts.OptionVotes, counts.TotalVotes, true, null);
    }

    public async Task<ChatPollVoteRemovalResult?> RemoveVoteAsync(int pollId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var poll = await LockPollAsync(connection, transaction, pollId, cancellationToken);
        if (poll == null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        await using var optionCommand = connection.CreateCommand();
        optionCommand.Transaction = transaction;
        optionCommand.CommandText = "SELECT OptionId FROM dbo.ChatPollVotes WHERE PollId = @PollId AND UserId = @UserId";
        optionCommand.AddParameter("@PollId", pollId);
        optionCommand.AddParameter("@UserId", userId);
        var optionIdObj = await optionCommand.ExecuteScalarAsync(cancellationToken);
        if (optionIdObj == null || optionIdObj == DBNull.Value)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        var optionId = Convert.ToInt32(optionIdObj);
        await using var deleteCommand = connection.CreateCommand();
        deleteCommand.Transaction = transaction;
        deleteCommand.CommandText = "DELETE FROM dbo.ChatPollVotes WHERE PollId = @PollId AND UserId = @UserId";
        deleteCommand.AddParameter("@PollId", pollId);
        deleteCommand.AddParameter("@UserId", userId);
        await deleteCommand.ExecuteNonQueryAsync(cancellationToken);

        var counts = await GetVoteCountsAsync(connection, transaction, pollId, optionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ChatPollVoteRemovalResult(pollId, poll.GroupId, optionId, counts.OptionVotes);
    }

    /// <returns>Why the vote must be refused, or null when it may be stored.</returns>
    private static async Task<string?> FindVoteErrorAsync(
        DbConnection connection, DbTransaction transaction, LockedPoll? poll, int pollId, int optionId, int userId, CancellationToken cancellationToken)
    {
        if (poll == null)
            return ChatPollVoteErrors.PollNotFound;
        if (poll.IsExpired)
            return ChatPollVoteErrors.PollExpired;
        if (!await ExistsAsync("dbo.ChatPollOptions WHERE Id = @optionId AND PollId = @pollId"))
            return ChatPollVoteErrors.OptionDoesNotBelongToPoll;
        return await ExistsAsync("dbo.ChatPollVotes WHERE PollId = @pollId AND UserId = @userId")
            ? ChatPollVoteErrors.DuplicateVote
            : null;

        Task<bool> ExistsAsync(string source) => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM {source}) THEN 1 ELSE 0 END AS bit)",
            new { pollId, optionId, userId }, transaction, cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Holds the poll until the transaction ends, so votes of one poll are stored one after the other. The table has no
    /// unique index on poll and user, because an older database may already hold duplicates.
    /// </summary>
    private static Task<LockedPoll?> LockPollAsync(DbConnection connection, DbTransaction transaction, int pollId, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<LockedPoll>(new CommandDefinition($@"
            SELECT GroupId, CAST(CASE WHEN ExpiresAt <= {TurkeySqlTime.Now} THEN 1 ELSE 0 END AS bit) AS IsExpired
            FROM dbo.ChatPolls{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id = @pollId AND IsActive = 1{connection.Dialect().ForUpdate()}",
            new { pollId }, transaction, cancellationToken: cancellationToken));

    private static async Task<(int OptionVotes, int TotalVotes)> GetVoteCountsAsync(DbConnection connection, DbTransaction transaction, int pollId, int optionId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"
            SELECT
                (SELECT CAST(COUNT(1) AS int) FROM dbo.ChatPollVotes WHERE OptionId = @OptionId),
                (SELECT CAST(COUNT(1) AS int) FROM dbo.ChatPollVotes WHERE PollId = @PollId)";
        command.AddParameter("@OptionId", optionId);
        command.AddParameter("@PollId", pollId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (0, 0);
        }

        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private sealed record LockedPoll(int GroupId, bool IsExpired);
}
