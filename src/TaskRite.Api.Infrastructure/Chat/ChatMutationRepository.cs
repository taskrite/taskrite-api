using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed partial class ChatMutationRepository : IChatMutationRepository
{
    private readonly IConfiguration _outboxConfiguration;
    private readonly TaskRiteDatabase _database;

    public ChatMutationRepository(IConfiguration configuration)
    {
        _outboxConfiguration = configuration;
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<string?> GetGroupNameAsync(int groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand("SELECT Name FROM dbo.ChatGroups WHERE Id = @GroupId");
        command.AddParameter("@GroupId", groupId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task<int> InsertMessageAsync(int groupId, int userId, string message, int? replyToMessageId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        await HoldSendRightsAsync(connection, transaction, groupId, userId, cancellationToken);
        var scope = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            """
            SELECT p.ID FROM dbo.ChatGroups g
            JOIN dbo.Products p ON p.ID=g.ProductId
            JOIN dbo.Users u ON u.ID=@UserId
            WHERE g.Id=@GroupId AND g.IsActive=1 AND u.Is_Delete=0 AND u.Is_Active=1
              AND EXISTS(SELECT 1 FROM dbo.ChatGroupMembers m WHERE m.GroupId=g.Id AND m.UserId=@UserId)
              AND
            """ + " " + ProductMembershipAccess.EligibleMemberPredicate,
            new { GroupId = groupId, UserId = userId }, transaction,
            commandTimeout: 5, cancellationToken: cancellationToken));
        if (scope is null)
            throw new DurableChatException(403, "chat_forbidden");

        if (replyToMessageId.HasValue &&
            await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT Id FROM dbo.ChatMessages WHERE Id=@Id AND GroupId=@GroupId" + connection.Dialect().ForShare(),
                new { Id = replyToMessageId, GroupId = groupId }, transaction,
                commandTimeout: 5, cancellationToken: cancellationToken)) is null)
            throw new DurableChatException(400, "chat_reply_invalid");

        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            INSERT INTO dbo.ChatMessages (GroupId, UserId, Message, SentAt, ReplyToMessageId)
            VALUES (@GroupId, @UserId, @Message, @SentAt, @ReplyToMessageId)
            """ + connection.Dialect().ReturnIdentity(),
            new
            {
                GroupId = groupId,
                UserId = userId,
                Message = message,
                SentAt = TurkeyTime.Now,
                ReplyToMessageId = replyToMessageId
            },
            transaction, commandTimeout: 5, cancellationToken: cancellationToken));
        if (messageId <= 0)
            throw new DurableChatException(503, "chat_store_unavailable");
        await transaction.CommitAsync(cancellationToken);
        return messageId;
    }

    /// <summary>
    /// Keeps the conversation, the membership and the product access of a sender as they are until the commit. SQL
    /// Server's Serializable reads do this themselves. The shared lock on the conversation comes before the message
    /// gets its number; <see cref="ChatQueryRepository.MarkGroupMessagesReadAsync"/> relies on that.
    /// </summary>
    private static async Task HoldSendRightsAsync(
        DbConnection connection, DbTransaction transaction, int groupId, int userId, CancellationToken cancellationToken)
    {
        if (connection.Dialect().Provider != DatabaseProvider.PostgreSql)
            return;
        var productId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT ProductId FROM dbo.ChatGroups WHERE Id=@groupId FOR SHARE", new { groupId }, transaction,
            commandTimeout: 5, cancellationToken: cancellationToken));
        if (productId is null)
            return;
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT 1 FROM dbo.ChatGroupMembers WHERE GroupId=@groupId AND UserId=@userId ORDER BY Id FOR SHARE", new { groupId, userId }, transaction,
            commandTimeout: 5, cancellationToken: cancellationToken));
        await AccessRowLocks.HoldAsync(transaction, productId.Value, userId, cancellationToken);
    }

    public async Task<int?> GetUserIdByUsernameAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand("SELECT ID FROM dbo.Users WHERE Username = @Username");
        command.AddParameter("@Username", username);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result == null || result == DBNull.Value ? null : Convert.ToInt32(result);
    }

    public async Task InsertMentionAsync(int messageId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            INSERT INTO dbo.ChatMessageMentions (MessageId, UserId, CreatedAt)
            VALUES (@MessageId, @UserId, {TurkeySqlTime.Now})");
        command.AddParameter("@MessageId", messageId);
        command.AddParameter("@UserId", userId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<ChatConversationPinState?> GetPinStateAsync(int productId, int userId, int conversationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            SELECT{_database.Dialect.Top("1")}Id, IsDeleted, SortOrder
            FROM dbo.ChatConversationPins
            WHERE ProductId = @ProductId
              AND UserId = @UserId
              AND ConversationId = @ConversationId
            ORDER BY Id DESC{_database.Dialect.Limit("1")}");
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        command.AddParameter("@ConversationId", conversationId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new ChatConversationPinState(
            reader.GetInt32(0),
            reader.IsDBNull(1) || reader.GetBoolean(1),
            reader.IsDBNull(2) ? 0 : reader.GetInt32(2));
    }

    public async Task<int> CountActivePinsExcludingAsync(int productId, int userId, int conversationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand(@"
            SELECT COUNT(1)
            FROM dbo.ChatConversationPins
            WHERE ProductId = @ProductId
              AND UserId = @UserId
              AND IsDeleted = 0
              AND ConversationId <> @ConversationId");
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        command.AddParameter("@ConversationId", conversationId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<int> GetNextPinSortOrderAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand(@"
            SELECT ISNULL(MAX(SortOrder), 0) + 1
            FROM dbo.ChatConversationPins
            WHERE ProductId = @ProductId
              AND UserId = @UserId
              AND IsDeleted = 0");
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task RevivePinAsync(int pinId, int sortOrder, int updatedBy, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            UPDATE dbo.ChatConversationPins
            SET IsDeleted = 0,
                SortOrder = @SortOrder,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UpdatedBy
            WHERE Id = @Id");
        command.AddParameter("@SortOrder", sortOrder);
        command.AddParameter("@UpdatedBy", updatedBy);
        command.AddParameter("@Id", pinId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task InsertPinAsync(int productId, int userId, int conversationId, int sortOrder, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            INSERT INTO dbo.ChatConversationPins
                (ProductId, UserId, ConversationId, SortOrder, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted)
            VALUES
                (@ProductId, @UserId, @ConversationId, @SortOrder, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, @UserId, @UserId, 0)");
        command.AddParameter("@ProductId", productId);
        command.AddParameter("@UserId", userId);
        command.AddParameter("@ConversationId", conversationId);
        command.AddParameter("@SortOrder", sortOrder);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task UnpinAsync(int conversationId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"
            UPDATE dbo.ChatConversationPins
            SET IsDeleted = 1,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE ConversationId = @ConversationId
              AND UserId = @UserId
              AND IsDeleted = 0");
        command.AddParameter("@ConversationId", conversationId);
        command.AddParameter("@UserId", userId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task UpdatePinnedOrderAsync(int productId, int userId, IReadOnlyList<int> conversationIdsInOrder, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);

        for (var index = 0; index < conversationIdsInOrder.Count; index++)
        {
            await using var command = connection.CreateCommand($@"
                UPDATE dbo.ChatConversationPins
                SET SortOrder = @SortOrder,
                    UpdatedAt = {TurkeySqlTime.Now},
                    UpdatedBy = @UserId
                WHERE ProductId = @ProductId
                  AND UserId = @UserId
                  AND ConversationId = @ConversationId
                  AND IsDeleted = 0");
            command.AddParameter("@SortOrder", index + 1);
            command.AddParameter("@UserId", userId);
            command.AddParameter("@ProductId", productId);
            command.AddParameter("@ConversationId", conversationIdsInOrder[index]);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
