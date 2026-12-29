using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatQueryRepository : IChatQueryRepository
{
    private readonly TaskRiteDatabase _database;

    public ChatQueryRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyList<ChatConversationListRow>> GetConversationsForUserAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = CreateConversationListCommand(connection, pinnedOnly: false);
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        return await ReadConversationRowsAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatConversationListRow>> GetPinnedConversationsForUserAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = CreateConversationListCommand(connection, pinnedOnly: true);
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        return await ReadConversationRowsAsync(command, cancellationToken);
    }

    public async Task<int> MarkGroupMessagesReadAsync(int groupId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var inserted = await connection.ExecuteAsync(new CommandDefinition(
            MarkReadSql, new { GroupId = groupId, UserId = userId }, cancellationToken: cancellationToken));
        await MoveWatermarkAsync(connection, groupId, userId, cancellationToken);
        return inserted;
    }

    /// <summary>
    /// The watermark must not pass over a message that has a number but is not committed yet. SQL Server's reads wait
    /// for such a message. PostgreSQL's do not see it, so there the conversation is locked: every sender holds a
    /// shared lock on it from before the message gets its number until the commit.
    /// </summary>
    private static async Task MoveWatermarkAsync(DbConnection connection, int groupId, int userId, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            await connection.ExecuteAsync(new CommandDefinition(
                "SELECT 1 FROM dbo.ChatGroups WHERE Id = @groupId FOR UPDATE", new { groupId }, transaction, cancellationToken: cancellationToken));
        var watermark = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            ReadWatermarkSql, new { GroupId = groupId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (watermark.HasValue)
            await connection.ExecuteAsync(new CommandDefinition(
                MoveWatermarkSql, new { GroupId = groupId, UserId = userId, Watermark = watermark }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    private const string CurrentWatermark = "ISNULL((SELECT MAX(LastReadMessageId) FROM dbo.ChatGroupMembers WHERE GroupId = @GroupId AND UserId = @UserId), 0)";

    // Messages at or below the member's watermark are all read, so only those above it are looked at.
    internal const string MarkReadSql = $@"
            INSERT INTO dbo.ChatMessageReads (ChatMessageId, UserId, ReadAt)
            SELECT m.Id, @UserId, {TurkeySqlTime.Now}
            FROM dbo.ChatMessages m
            LEFT JOIN dbo.ChatMessageReads r
                ON r.ChatMessageId = m.Id AND r.UserId = @UserId
            WHERE m.GroupId = @GroupId
              AND m.Id > {CurrentWatermark}
              AND m.UserId <> @UserId
              AND r.Id IS NULL";

    // The new watermark is the message just below the lowest one still unread (a message committed
    // out of order while this ran), or the conversation's newest message when none is: it never
    // passes over an unread message, so counting only above it gives the same count as before.
    internal const string ReadWatermarkSql = $@"
            SELECT ISNULL(
                (SELECT MIN(m.Id) - 1
                 FROM dbo.ChatMessages m
                 WHERE m.GroupId = @GroupId
                   AND m.Id > {CurrentWatermark}
                   AND m.UserId <> @UserId
                   AND NOT EXISTS (SELECT 1 FROM dbo.ChatMessageReads r WHERE r.ChatMessageId = m.Id AND r.UserId = @UserId)),
                (SELECT MAX(m.Id) FROM dbo.ChatMessages m WHERE m.GroupId = @GroupId))";

    internal const string MoveWatermarkSql = @"
            UPDATE dbo.ChatGroupMembers
            SET LastReadMessageId = @Watermark
            WHERE GroupId = @GroupId
              AND UserId = @UserId
              AND @Watermark > ISNULL(LastReadMessageId, 0)";

    public async Task<IReadOnlyList<ChatGroupMemberRow>> GetGroupMembersAsync(int groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand(@"
            SELECT m.UserId, u.Username, m.JoinedAt, up.Name, up.Surname, up.AvatarUrl
            FROM dbo.ChatGroupMembers m
            INNER JOIN dbo.Users u ON u.ID = m.UserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE m.GroupId = @GroupId
            ORDER BY m.JoinedAt ASC");
        command.AddParameter("@GroupId", groupId);

        var members = new List<ChatGroupMemberRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            members.Add(new ChatGroupMemberRow(
                groupId,
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetDateTime(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return members;
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<ChatGroupMemberRow>>> GetMembersForGroupsAsync(IReadOnlyCollection<int> groupIds, CancellationToken cancellationToken = default)
    {
        if (groupIds.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<ChatGroupMemberRow>>();
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();

        var parameterNames = new List<string>();
        var index = 0;
        foreach (var groupId in groupIds.Where(id => id > 0).Distinct())
        {
            var parameterName = $"@GroupId{index++}";
            parameterNames.Add(parameterName);
            command.AddParameter(parameterName, groupId);
        }

        if (parameterNames.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<ChatGroupMemberRow>>();
        }

        // The IN list is made only from internally generated parameter names; values are bound below.
        // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        command.CommandText = $@"
            SELECT
                m.GroupId,
                m.UserId,
                u.Username,
                m.JoinedAt,
                COALESCE(up.Name, u.Name) AS Name,
                COALESCE(up.Surname, u.Surname) AS Surname,
                up.AvatarUrl
            FROM dbo.ChatGroupMembers m
            INNER JOIN dbo.Users u ON u.ID = m.UserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE m.GroupId IN ({string.Join(", ", parameterNames)})
            ORDER BY m.GroupId, m.JoinedAt";

        var membersByGroup = new Dictionary<int, List<ChatGroupMemberRow>>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var groupId = reader.GetInt32(0);
            if (!membersByGroup.TryGetValue(groupId, out var members))
            {
                members = new List<ChatGroupMemberRow>();
                membersByGroup[groupId] = members;
            }

            members.Add(new ChatGroupMemberRow(
                groupId,
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetDateTime(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return membersByGroup.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<ChatGroupMemberRow>)pair.Value);
    }

    public async Task<ChatSharedItemsProjection> GetConversationSharedItemsAsync(int groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var dialect = connection.Dialect();
        // Earlier versions stored the names of a shared task capitalised.
        var sharedTaskId = dialect.TryInt($"COALESCE({JsonText(dialect, "task.taskId")}, {JsonText(dialect, "Task.taskId")})");
        command.CommandText = $@"
            WITH LatestTaskShares AS
            (
                SELECT
                    m.Id AS SharedMessageId,
                    m.SentAt AS SharedAt,
                    su.Username AS SharedByUsername,
                    {ChatUserQueries.DisplayNameSql("su", "sup")} AS SharedByName,
                    g.ProductId,
                    {sharedTaskId} AS TaskId,
                    ROW_NUMBER() OVER
                    (
                        PARTITION BY {sharedTaskId}
                        ORDER BY m.SentAt DESC, m.Id DESC
                    ) AS RowNum
                FROM dbo.ChatMessages m
                INNER JOIN dbo.ChatGroups g ON g.Id = m.GroupId AND g.IsActive = 1
                INNER JOIN dbo.Users su ON su.ID = m.UserId
                LEFT JOIN dbo.User_Profiles sup ON sup.User_ID = su.ID
                WHERE m.GroupId = @GroupId
                  AND ISJSON(m.Message) = 1
                  AND COALESCE({JsonText(dialect, "type")}, {JsonText(dialect, "Type")}) = 'task'
            )
            SELECT
                t.Id,
                t.AssigneeId,
                t.Title,
                t.Priority,
                t.DueDate,
                ISNULL(t.Status, pc.ColumnName) AS StatusText,
                ISNULL(assignee.Username, t.Assignee) AS AssignedTo,
                pc.ColumnName AS StatusColumn,
                taskShares.SharedAt,
                taskShares.SharedByUsername,
                taskShares.SharedByName,
                taskShares.SharedMessageId
            FROM LatestTaskShares taskShares
            INNER JOIN dbo.Tasks t
                ON t.Id = taskShares.TaskId
               AND t.ProductId = taskShares.ProductId
            LEFT JOIN dbo.Users assignee
                ON assignee.ID = t.AssigneeId
            LEFT JOIN dbo.ProductColumns pc
                ON pc.Id = t.ProductColumnId
            WHERE taskShares.RowNum = 1
              AND taskShares.TaskId IS NOT NULL
              AND (t.IsDeleted = 0 OR t.IsDeleted IS NULL)
            ORDER BY taskShares.SharedAt DESC;

            WITH LatestTicketShares AS
            (
                SELECT
                    m.Id AS SharedMessageId,
                    m.SentAt AS SharedAt,
                    su.Username AS SharedByUsername,
                    {ChatUserQueries.DisplayNameSql("su", "sup")} AS SharedByName,
                    g.ProductId,
                    {dialect.TryInt(JsonText(dialect, "ticket.id"))} AS TicketId,
                    ROW_NUMBER() OVER
                    (
                        PARTITION BY {dialect.TryInt(JsonText(dialect, "ticket.id"))}
                        ORDER BY m.SentAt DESC, m.Id DESC
                    ) AS RowNum
                FROM dbo.ChatMessages m
                INNER JOIN dbo.ChatGroups g ON g.Id = m.GroupId AND g.IsActive = 1
                INNER JOIN dbo.Users su ON su.ID = m.UserId
                LEFT JOIN dbo.User_Profiles sup ON sup.User_ID = su.ID
                WHERE m.GroupId = @GroupId
                  AND ISJSON(m.Message) = 1
                  AND {JsonText(dialect, "type")} = 'support_ticket'
            )
            SELECT
                st.ID,
                st.Title,
                st.Description,
                st.Status,
                st.Priority,
                ISNULL(fd.Name, '') AS FromDepartment,
                ISNULL(td.Name, '') AS ToDepartment,
                creator.Username AS CreatedBy,
                ISNULL(assignee.Username, 'Unassigned') AS AssignedTo,
                st.Created_At,
                st.Updated_At,
                ticketShares.SharedAt,
                ticketShares.SharedByUsername,
                ticketShares.SharedByName,
                ticketShares.SharedMessageId
            FROM LatestTicketShares ticketShares
            INNER JOIN dbo.Support_Tickets_Interactive st
                ON st.ID = ticketShares.TicketId
               AND st.Product_ID = ticketShares.ProductId
            LEFT JOIN dbo.Departments fd
                ON fd.ID = st.From_Department
            LEFT JOIN dbo.Departments td
                ON td.ID = st.To_Department
            INNER JOIN dbo.Users creator
                ON creator.ID = st.Created_By
            LEFT JOIN dbo.Users assignee
                ON assignee.ID = st.Assigned_To
            WHERE ticketShares.RowNum = 1
              AND ticketShares.TicketId IS NOT NULL
              AND (st.Is_Deleted = 0 OR st.Is_Deleted IS NULL)
            ORDER BY ticketShares.SharedAt DESC;";
        command.AddParameter("@GroupId", groupId);

        var tasks = new List<ChatSharedTaskRow>();
        var tickets = new List<ChatSharedTicketRow>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tasks.Add(new ChatSharedTaskRow(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2),
                reader.IsDBNull(3) ? "" : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                reader.IsDBNull(5) ? "" : reader.GetString(5),
                reader.IsDBNull(6) ? "Unassigned" : reader.GetString(6),
                reader.IsDBNull(7) ? "" : reader.GetString(7),
                reader.GetDateTime(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetInt32(11)));
        }

        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                tickets.Add(new ChatSharedTicketRow(
                    reader.GetInt32(0),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    reader.IsDBNull(2) ? "" : reader.GetString(2),
                    reader.IsDBNull(3) ? "open" : reader.GetString(3),
                    reader.IsDBNull(4) ? "medium" : reader.GetString(4),
                    reader.IsDBNull(5) ? "" : reader.GetString(5),
                    reader.IsDBNull(6) ? "" : reader.GetString(6),
                    reader.IsDBNull(7) ? "" : reader.GetString(7),
                    reader.IsDBNull(8) ? "Unassigned" : reader.GetString(8),
                    reader.IsDBNull(9) ? TurkeyTime.Now : reader.GetDateTime(9),
                    reader.IsDBNull(10) ? null : reader.GetDateTime(10),
                    reader.GetDateTime(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13),
                    reader.GetInt32(14)));
            }
        }

        return new ChatSharedItemsProjection(tasks, tickets);
    }

    /// <summary>A value inside the JSON of message <c>m</c> as text; NULL when it is missing.</summary>
    private static string JsonText(SqlDialect dialect, string path) => dialect.Provider == DatabaseProvider.PostgreSql
        // CASE, because PostgreSQL may otherwise read a message as JSON before ISJSON has excluded it. Unlike ISJSON,
        // the check for jsonb also excludes escapes that are no text, such as \u0000.
        ? $"(CASE WHEN pg_input_is_valid(m.Message, 'jsonb') THEN CAST(m.Message AS jsonb) #>> '{{{path.Replace('.', ',')}}}' END)"
        : $"JSON_VALUE(m.Message, '$.{path}')";

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    internal static DbCommand CreateConversationListCommand(DbConnection connection, bool pinnedOnly)
    {
        var dialect = connection.Dialect();
        var command = connection.CreateCommand();
        command.CommandText = $@"
            SELECT
                g.Id,
                CASE
                    WHEN g.IsGroup = 1 THEN g.Name
                    ELSE (
                        SELECT{dialect.Top("1")}{ChatUserQueries.DisplayNameSql("u", "up")}
                        FROM dbo.ChatGroupMembers cgm
                        INNER JOIN dbo.Users u ON u.ID = cgm.UserId
                        LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
                        WHERE cgm.GroupId = g.Id
                          AND cgm.UserId <> @UserId
                        ORDER BY cgm.JoinedAt{dialect.Limit("1")}
                    )
                END AS Name,
                g.ProductId,
                g.CreatedBy,
                g.CreatedAt,
                g.IsGroup,
                lastMessage.Message,
                lastMessage.SentAt,
                (SELECT{dialect.Top("1")}{ChatUserQueries.DisplayNameSql("u", "up")}
                 FROM dbo.Users u
                 LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
                 WHERE u.ID = lastMessage.UserId{dialect.Limit("1")}) AS UsernameDisplay,
                (SELECT CAST(COUNT(1) AS int)
                 FROM dbo.ChatMessages m
                 WHERE m.GroupId = g.Id
                   AND m.Id > ISNULL(gm.LastReadMessageId, 0)
                   AND m.UserId <> @UserId
                   AND NOT EXISTS
                   (
                       SELECT 1
                       FROM dbo.ChatMessageReads r
                       WHERE r.ChatMessageId = m.Id
                         AND r.UserId = @UserId
                   )) AS UnreadCount,
                CAST(CASE WHEN pins.Id IS NULL THEN 0 ELSE 1 END AS bit) AS IsPinned,
                pins.SortOrder,
                CAST(0 AS bit) AS HasMention,
                (SELECT CAST(COUNT(1) AS int) FROM dbo.ChatGroupMembers member WHERE member.GroupId = g.Id) AS MemberCount,
                g.PhotoUrl
            FROM dbo.ChatGroups g
            INNER JOIN dbo.ChatGroupMembers gm
                ON gm.GroupId = g.Id
               AND gm.UserId = @UserId
            LEFT JOIN dbo.ChatMessages lastMessage
                ON lastMessage.Id = (
                    SELECT{dialect.Top("1")}cm.Id
                    FROM dbo.ChatMessages cm
                    WHERE cm.GroupId = g.Id
                      AND cm.ThreadOnly = 0
                    ORDER BY cm.SentAt DESC, cm.Id DESC{dialect.Limit("1")}
                )
            {(pinnedOnly ? "INNER" : "LEFT")} JOIN dbo.ChatConversationPins pins
                ON pins.ConversationId = g.Id
               AND pins.ProductId = g.ProductId
               AND pins.UserId = @UserId
               AND pins.IsDeleted = 0
            WHERE g.ProductId = @ProductId
              AND g.IsActive = 1
            ORDER BY
                {(pinnedOnly ? "pins.SortOrder" : "CASE WHEN pins.Id IS NULL THEN 1 ELSE 0 END, pins.SortOrder")},
                ISNULL(lastMessage.SentAt, g.CreatedAt) DESC,
                g.CreatedAt DESC";
        return command;
    }

    private static async Task<IReadOnlyList<ChatConversationListRow>> ReadConversationRowsAsync(DbCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<ChatConversationListRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ChatConversationListRow(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetDateTime(4),
                reader.GetBoolean(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetDateTime(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
                !reader.IsDBNull(10) && reader.GetBoolean(10),
                reader.IsDBNull(11) ? null : reader.GetInt32(11),
                !reader.IsDBNull(12) && reader.GetBoolean(12),
                reader.IsDBNull(13) ? 0 : reader.GetInt32(13),
                reader.IsDBNull(14) ? null : reader.GetString(14)));
        }

        return rows;
    }
}

