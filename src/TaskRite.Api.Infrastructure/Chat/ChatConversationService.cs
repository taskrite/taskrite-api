using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatConversationService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IProductAccessService productAccess,
    IWorkItemAccessService workItemAccess,
    IChatQueryRepository chatQueries) : IChatConversationService
{
    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<List<UserListItemDto>>> GetProductUsersAsync(ChatCaller caller, int productId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await productAccess.HasAccessAsync(productId, caller.UserId))
            return ChatError.Forbidden;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
                    SELECT
                        u.ID,
                        u.Username,
                        u.Mail,
                        COALESCE(up.Name, u.Name) AS Name,
                        COALESCE(up.Surname, u.Surname) AS Surname,
                        up.AvatarUrl
                    FROM dbo.Product_Users pu
                    INNER JOIN dbo.Users u ON u.ID = pu.User_ID
                    LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
                    WHERE pu.Product_ID = @productId AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL) AND (u.Is_Delete = 0 OR u.Is_Delete IS NULL) AND (u.Is_Active = 1)
                ";
        command.AddParameter("@productId", productId);

        var users = new List<UserListItemDto>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            users.Add(new UserListItemDto
            {
                id = reader.GetInt32(0),
                username = reader.GetString(1),
                mail = reader.StringOrNull(2),
                name = reader.StringOrNull(3),
                surname = reader.StringOrNull(4),
                avatarUrl = reader.StringOrNull(5)
            });
        }
        return users;
    }

    public Task<ChatResult<List<GroupListItemDto>>> GetConversationsAsync(ChatCaller caller, int productId, CancellationToken cancellationToken)
        => ListConversationsAsync(caller, productId, chatQueries.GetConversationsForUserAsync, cancellationToken);

    public Task<ChatResult<List<GroupListItemDto>>> GetPinnedConversationsAsync(ChatCaller caller, int productId, CancellationToken cancellationToken)
        => ListConversationsAsync(caller, productId, chatQueries.GetPinnedConversationsForUserAsync, cancellationToken);

    private async Task<ChatResult<List<GroupListItemDto>>> ListConversationsAsync(
        ChatCaller caller,
        int productId,
        Func<int, int, CancellationToken, Task<IReadOnlyList<ChatConversationListRow>>> readRows,
        CancellationToken cancellationToken)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await productAccess.HasAccessAsync(productId, caller.UserId))
            return ChatError.Forbidden;

        var rows = await readRows(productId, caller.UserId, cancellationToken);
        var conversations = rows.Select(ToListItem).ToList();
        await AddMembersAsync(conversations);
        if (conversations.Count > 0)
        {
            await AddDescriptionsAsync(conversations, cancellationToken);
            await AddMutesAsync(conversations, caller.UserId, cancellationToken);
        }
        return conversations;
    }

    private async Task AddMembersAsync(List<GroupListItemDto> conversations)
    {
        var membersByGroup = await chatQueries.GetMembersForGroupsAsync(conversations.Select(conversation => conversation.id).ToList());
        foreach (var conversation in conversations)
            if (membersByGroup.TryGetValue(conversation.id, out var members))
                conversation.users = members.Select(ToMember).ToList();
    }

    /// <summary>Fills in each group's description.</summary>
    private async Task AddDescriptionsAsync(List<GroupListItemDto> conversations, CancellationToken cancellationToken)
    {
        var ids = conversations.Where(conversation => conversation.isGroup).Select(conversation => conversation.id).ToList();
        if (ids.Count == 0)
            return;
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var descriptions = (await connection.QueryAsync<(int Id, string? Description)>(
            "SELECT Id, Description FROM dbo.ChatGroups WHERE Id IN @ids AND Description IS NOT NULL", new { ids }))
            .ToDictionary(row => row.Id, row => row.Description);
        foreach (var conversation in conversations)
            if (descriptions.TryGetValue(conversation.id, out var description))
                conversation.description = description;
    }

    /// <summary>Marks the caller's muted conversations.</summary>
    private async Task AddMutesAsync(List<GroupListItemDto> conversations, int userId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var mutedIds = (await connection.QueryAsync<int>(
            "SELECT ConversationId FROM dbo.ChatConversationMutes WHERE UserId=@userId", new { userId })).ToHashSet();
        foreach (var conversation in conversations)
            conversation.isMuted = mutedIds.Contains(conversation.id);
    }

    public async Task<ChatResult<ConversationSharedItemsDto>> GetSharedItemsAsync(
        ChatCaller caller, int groupId, CancellationToken cancellationToken)
    {
        var userId = caller.UserId;
        if (userId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId, userId))
            return ChatError.Forbidden;

        var shared = await chatQueries.GetConversationSharedItemsAsync(groupId, cancellationToken);
        var visible = new ConversationSharedItemsDto();
        foreach (var task in shared.Tasks)
            if (await workItemAccess.CanAccessTaskAsync(task.TaskId, userId))
                visible.tasks.Add(ToSharedTask(task));
        foreach (var ticket in shared.Tickets)
            if (await workItemAccess.CanAccessSupportTicketAsync(ticket.Id, userId))
                visible.tickets.Add(ToSharedTicket(ticket));

        // Membership may have ended while the items were checked one by one.
        return await workItemAccess.CanAccessChatGroupAsync(groupId, userId) ? visible : ChatError.Forbidden;
    }

    public async Task<ChatResult<List<MemberListItemDto>>> GetMembersAsync(ChatCaller caller, int groupId, CancellationToken cancellationToken)
    {
        if (await CheckMemberAsync(caller, groupId) is { } error)
            return error;

        await chatQueries.MarkGroupMessagesReadAsync(groupId, caller.UserId);
        var members = await chatQueries.GetGroupMembersAsync(groupId, cancellationToken);
        return members.Select(ToMember).ToList();
    }

    public async Task<ChatResult<ConversationReadResponse>> MarkAsReadAsync(ChatCaller caller, int groupId)
    {
        if (await CheckMemberAsync(caller, groupId) is { } error)
            return error;

        var insertedRows = await chatQueries.MarkGroupMessagesReadAsync(groupId, caller.UserId);
        await realtime.Conversation(groupId).SendAsync("MessagesRead", groupId, caller.Username);
        return new ConversationReadResponse(groupId, insertedRows);
    }

    private async Task<ChatError?> CheckMemberAsync(ChatCaller caller, int groupId)
    {
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.Forbidden;
        return string.IsNullOrEmpty(caller.Username) ? ChatError.Unauthorized : null;
    }

    private static GroupListItemDto ToListItem(ChatConversationListRow row) => new()
    {
        id = row.Id,
        name = row.Name,
        productId = row.ProductId,
        createdBy = row.CreatedBy,
        createdAt = row.CreatedAt,
        isGroup = row.IsGroup,
        lastMessage = TaskShareContent.ReferenceOnly(row.LastMessage),
        lastMessageSentAt = row.LastMessageSentAt,
        lastMessageUsername = row.LastMessageUsername,
        unreadCount = row.UnreadCount,
        isPinned = row.IsPinned,
        pinOrder = row.PinOrder,
        hasMention = row.HasMention,
        memberCount = row.MemberCount,
        photoUrl = row.PhotoUrl
    };

    private static MemberListItemDto ToMember(ChatGroupMemberRow member) => new()
    {
        userId = member.UserId,
        username = member.Username,
        joinedAt = member.JoinedAt,
        name = member.Name,
        surname = member.Surname,
        avatarUrl = member.AvatarUrl
    };

    private static ConversationSharedTaskDto ToSharedTask(ChatSharedTaskRow task) => new()
    {
        taskId = task.TaskId,
        taskOwner = task.TaskOwner,
        title = task.Title,
        priority = task.Priority,
        dueDate = task.DueDate,
        statusText = task.StatusText,
        assignedTo = task.AssignedTo,
        statusColumn = task.StatusColumn,
        sharedAt = task.SharedAt,
        sharedByUsername = task.SharedByUsername,
        sharedByName = task.SharedByName,
        sharedMessageId = task.SharedMessageId
    };

    private static ConversationSharedTicketDto ToSharedTicket(ChatSharedTicketRow ticket) => new()
    {
        id = ticket.Id,
        title = ticket.Title,
        description = ticket.Description,
        status = ticket.Status,
        priority = ticket.Priority,
        fromDepartment = ticket.FromDepartment,
        toDepartment = ticket.ToDepartment,
        createdBy = ticket.CreatedBy,
        assignedTo = ticket.AssignedTo,
        createdAt = ticket.CreatedAt,
        updatedAt = ticket.UpdatedAt,
        sharedAt = ticket.SharedAt,
        sharedByUsername = ticket.SharedByUsername,
        sharedByName = ticket.SharedByName,
        sharedMessageId = ticket.SharedMessageId
    };
}
