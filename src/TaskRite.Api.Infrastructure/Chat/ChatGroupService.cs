using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatGroupService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IProductAccessService productAccess,
    IWorkItemAccessService workItemAccess,
    IRealtimeMembershipRevoker? realtimeRevoker = null) : IChatGroupService
{
    public const int MaxGroupDescriptionLength = 500;
    private const int MaxGroupNameLength = 100;
    private const string ConversationNotFound = "Chat not found.";
    private const string ConversationNotCreated = "Could not create the chat";
    private static readonly TimeSpan PairLockTimeout = TimeSpan.FromSeconds(10);

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<CreateGroupWithUsersDto>> CreateDirectConversationAsync(ChatCaller caller, CreateDirectGroupDto dto)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (dto == null || dto.Usernames == null || dto.Usernames.Count != 2)
            return ChatError.Invalid("2 users are required.");
        if (dto.ProductId <= 0)
            return ChatError.Invalid("Invalid product ID.");
        if (!await productAccess.HasAccessAsync(dto.ProductId, caller.UserId))
            return ChatError.Forbidden;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        var userIds = await FindUserIdsAsync(connection, dto.Usernames[0], dto.Usernames[1]);
        if (userIds.Count != 2)
            return ChatError.Invalid("User(s) not found.");
        if (!userIds.Contains(caller.UserId))
            return ChatError.Forbidden;

        await using var transaction = await connection.BeginTransactionAsync();
        // Parallel requests for the same two people wait for each other. There is no row to lock yet, so the pair is locked.
        if (!await transaction.LockAsync($"TaskRite:DirectConversation:{dto.ProductId}:{userIds.Min()}:{userIds.Max()}", PairLockTimeout))
            return ChatError.Unexpected(ConversationNotCreated);
        if (await FindDirectConversationAsync(connection, transaction, dto.ProductId, userIds) is { } existing)
            return new CreateGroupWithUsersDto { Id = existing.Id, Name = existing.Name, Users = dto.Usernames };
        foreach (var userId in userIds)
            if (!await ChatUserQueries.IsProductUserAsync(connection, dto.ProductId, userId, transaction))
                return ChatError.Invalid("One of the users is not in this product.");

        var name = $"{dto.Usernames[0]}, {dto.Usernames[1]}";
        var conversationId = await InsertConversationAsync(connection, transaction, dto.ProductId, caller.UserId, name, isGroup: false);
        foreach (var userId in userIds)
            await InsertMemberAsync(connection, transaction, conversationId, userId, isAdmin: false);
        await transaction.CommitAsync();

        await realtime.PublishConversationListChangedAsync(dto.ProductId, conversationId, userIds);
        return new CreateGroupWithUsersDto { Id = conversationId, Name = name, Users = dto.Usernames };
    }

    private static async Task<List<int>> FindUserIdsAsync(DbConnection connection, string firstUsername, string secondUsername)
    {
        await using var command = connection.CreateCommand(@"SELECT ID, Username FROM dbo.Users WHERE Username IN (@u1, @u2)");
        command.AddParameter("@u1", firstUsername);
        command.AddParameter("@u2", secondUsername);

        var userIds = new List<int>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            userIds.Add(reader.GetInt32(0));
        return userIds;
    }

    // A group that happens to have only these two members is not their direct conversation. IsGroup is NOT NULL and
    // defaults to 1, so a row written before the application set it counts as a group.
    private static Task<DirectConversation?> FindDirectConversationAsync(
        DbConnection connection, DbTransaction transaction, int productId, List<int> userIds)
        => connection.QueryFirstOrDefaultAsync<DirectConversation>(@"
            SELECT g.Id, g.Name
            FROM dbo.ChatGroups g
            INNER JOIN dbo.ChatGroupMembers m ON m.GroupId = g.Id
            WHERE g.ProductId = @productId
              AND g.IsActive = 1
              AND g.IsGroup = 0
            GROUP BY g.Id, g.Name
            HAVING COUNT(DISTINCT m.UserId) = 2
               AND MIN(CASE WHEN m.UserId IN @userIds THEN 1 ELSE 0 END) = 1
            ORDER BY g.Id",
            new { productId, userIds }, transaction);

    private static Task<int> InsertConversationAsync(
        DbConnection connection, DbTransaction transaction, int productId, int createdBy, string name, bool isGroup)
        => connection.ExecuteScalarAsync<int>($@"
            INSERT INTO dbo.ChatGroups (Name, ProductId, CreatedBy, CreatedAt, IsActive, IsGroup)
            VALUES (@name, @productId, @createdBy, {TurkeySqlTime.Now}, 1, @isGroup){connection.Dialect().ReturnIdentity()}",
            new { name, productId, createdBy, isGroup }, transaction);

    private static Task InsertMemberAsync(DbConnection connection, DbTransaction transaction, int groupId, int userId, bool isAdmin)
        => connection.ExecuteAsync($@"
            INSERT INTO dbo.ChatGroupMembers (GroupId, UserId, JoinedAt, IsAdmin)
            VALUES (@groupId, @userId, {TurkeySqlTime.Now}, @isAdmin)",
            new { groupId, userId, isAdmin }, transaction);

    public async Task<ChatResult<CreateGroupResponseDto>> CreateGroupAsync(ChatCaller caller, CreateGroupDto dto)
    {
        if (!string.IsNullOrWhiteSpace(dto.Name) && dto.Name.Length > MaxGroupNameLength)
            return ChatError.Invalid("Group name can be at most 100 characters.");
        if (string.IsNullOrWhiteSpace(dto.Name) || dto.ProductId <= 0)
            return ChatError.Invalid("Group name and product ID are required.");
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        var creatorId = await GetUserIdOrZeroAsync(connection, caller.Username);
        if (!await productAccess.HasAccessAsync(dto.ProductId, creatorId))
            return ChatError.Forbidden;

        int[] memberIds = [creatorId, .. dto.UserIds.Where(id => id != creatorId).Distinct()];
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var userId in dto.UserIds.Distinct())
            if (!await ChatUserQueries.IsProductUserAsync(connection, dto.ProductId, userId, transaction))
                return ChatError.Invalid("One of the users to add is not a member of the product.");

        var groupId = await InsertConversationAsync(connection, transaction, dto.ProductId, creatorId, dto.Name, isGroup: true);
        foreach (var memberId in memberIds)
            await InsertMemberAsync(connection, transaction, groupId, memberId, isAdmin: memberId == creatorId);
        await transaction.CommitAsync();

        await realtime.PublishConversationListChangedAsync(dto.ProductId, groupId, memberIds);
        return new CreateGroupResponseDto { Id = groupId, Name = dto.Name, CreatedBy = creatorId };
    }

    public async Task<ChatResult<SuccessResponseDto>> RemoveMemberAsync(ChatCaller caller, RemoveMemberDto dto)
    {
        if (string.IsNullOrEmpty(caller.Username))
            return ChatError.Unauthorized;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        var userId = await GetUserIdOrZeroAsync(connection, caller.Username);
        if (!await workItemAccess.CanAccessChatGroupAsync(dto.GroupId, userId))
            return ChatError.Forbidden;
        if (!await IsGroupAdminAsync(connection, dto.GroupId, userId))
            return ChatError.Forbidden;
        if (realtimeRevoker == null)
            throw new InvalidOperationException("Realtime revocation service is required.");

        await using var deleteCommand = connection.CreateCommand("DELETE FROM ChatGroupMembers WHERE GroupId = @groupId AND UserId = @removeUserId");
        deleteCommand.AddParameter("@groupId", dto.GroupId);
        deleteCommand.AddParameter("@removeUserId", dto.UserId);
        // The revoker deletes the membership itself, so no event can reach the person in between.
        await realtimeRevoker.RevokeChatAsync(dto.GroupId, dto.UserId, () => deleteCommand.ExecuteNonQueryAsync());
        return new SuccessResponseDto { Message = "Member Remove successfully", Success = true };
    }

    private static async Task<bool> IsGroupAdminAsync(DbConnection connection, int groupId, int userId)
    {
        await using var command = connection.CreateCommand("SELECT IsAdmin FROM ChatGroupMembers WHERE GroupId = @groupId AND UserId = @userId");
        command.AddParameter("@groupId", groupId);
        command.AddParameter("@userId", userId);
        var isAdmin = await command.ExecuteScalarAsync();
        return isAdmin != null && Convert.ToBoolean(isAdmin);
    }

    // 0 for an unknown name: no access check accepts it.
    private static async Task<int> GetUserIdOrZeroAsync(DbConnection connection, string username)
    {
        await using var command = connection.CreateCommand("SELECT ID FROM Users WHERE Username = @username");
        command.AddParameter("@username", username);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    public async Task<ChatResult<GroupDescriptionResponse>> UpdateDescriptionAsync(
        ChatCaller caller, int groupId, UpdateGroupDescriptionDto? dto, CancellationToken cancellationToken)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        var description = string.IsNullOrWhiteSpace(dto?.Description) ? null : dto.Description.Trim();
        if (description is { Length: > MaxGroupDescriptionLength })
            return ChatError.Invalid($"Description can be at most {MaxGroupDescriptionLength} characters.");
        if (groupId <= 0 || !await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.NotFound(ConversationNotFound);

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var group = await connection.QuerySingleOrDefaultAsync<(int ProductId, int CreatedBy, bool IsGroup)>(
            "SELECT ProductId, CreatedBy, IsGroup FROM dbo.ChatGroups WHERE Id=@groupId AND IsActive=1", new { groupId });
        if (group == default)
            return ChatError.NotFound(ConversationNotFound);
        if (!group.IsGroup)
            return ChatError.Invalid("Only group chats have a description.");
        // Same rule as renaming: the person who created the group decides how it is described.
        if (group.CreatedBy != caller.UserId)
            return ChatError.Forbidden;

        await connection.ExecuteAsync("UPDATE dbo.ChatGroups SET Description=@description WHERE Id=@groupId", new { groupId, description });
        var memberIds = (await connection.QueryAsync<int>(
            "SELECT UserId FROM dbo.ChatGroupMembers WHERE GroupId=@groupId", new { groupId })).ToList();
        try
        {
            await realtime.PublishConversationListChangedAsync(group.ProductId, groupId, memberIds);
        }
        catch { /* saved; others see it on their next load */ }
        return new GroupDescriptionResponse(groupId, description);
    }

    /// <summary>
    /// The group's creator removes the group for everyone. The group is deactivated and loses its members,
    /// so no list shows it and every access check (membership) refuses it; the messages stay in the database.
    /// </summary>
    public async Task<ChatResult<GroupDeletedResponse>> DeleteGroupAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (groupId <= 0 || !await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.NotFound(ConversationNotFound);

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var group = await connection.QuerySingleOrDefaultAsync<(int ProductId, int CreatedBy, bool IsGroup)>(
            $"SELECT ProductId, CreatedBy, IsGroup FROM dbo.ChatGroups{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE Id=@groupId AND IsActive=1{connection.Dialect().ForUpdate()}",
            new { groupId }, transaction);
        if (group == default)
            return ChatError.NotFound(ConversationNotFound);
        if (!group.IsGroup)
            return ChatError.Invalid("Only group chats can be deleted.");
        // Same rule as renaming and the description: only the person who created the group.
        if (group.CreatedBy != caller.UserId)
            return ChatError.Forbidden;

        var memberIds = (await connection.QueryAsync<int>(
            "SELECT UserId FROM dbo.ChatGroupMembers WHERE GroupId=@groupId", new { groupId }, transaction)).ToList();
        await connection.ExecuteAsync(@"
                UPDATE dbo.ChatGroups SET IsActive=0 WHERE Id=@groupId;
                DELETE FROM dbo.ChatConversationPins WHERE ConversationId=@groupId;
                DELETE FROM dbo.ChatConversationMutes WHERE ConversationId=@groupId;
                DELETE FROM dbo.ChatGroupMembers WHERE GroupId=@groupId;", new { groupId }, transaction);
        await transaction.CommitAsync(cancellationToken);

        try
        {
            await realtime.PublishConversationListChangedAsync(group.ProductId, groupId, memberIds.Append(caller.UserId));
        }
        catch { /* deleted; the others' lists drop it on their next load */ }
        return new GroupDeletedResponse(groupId, Deleted: true);
    }

    private sealed record DirectConversation(int Id, string Name);
}
