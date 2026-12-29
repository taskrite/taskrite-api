using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatGroupActivityService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IUserDisplayInfoProvider userDisplay,
    IWorkItemAccessService workItemAccess,
    IChatQueryRepository chatQueries,
    ILogger<ChatGroupActivityService> logger) : IChatGroupActivityService
{
    private const int MaxGroupNameLength = 100;

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<IGroupChangeResponse>> AddMemberAsync(ChatCaller caller, AddMemberDto dto)
    {
        if (dto == null || dto.GroupId <= 0 || dto.UserId <= 0)
            return ChatError.Invalid();
        return await ChangeGroupAsync(caller, dto.GroupId, group => group.IsAdmin, group => InsertMemberAsync(group, dto.UserId));
    }

    public async Task<ChatResult<IGroupChangeResponse>> RenameAsync(ChatCaller caller, UpdateGroupNameDto dto)
    {
        if (dto == null || dto.GroupId <= 0 || string.IsNullOrWhiteSpace(dto.Name) || dto.Name.Trim().Length > MaxGroupNameLength)
            return ChatError.Invalid("Group name must contain 1 to 100 characters.");
        var name = dto.Name.Trim();
        return await ChangeGroupAsync(caller, dto.GroupId, IsCreator(caller), group => UpdateNameAsync(group, name));
    }

    public async Task<ChatResult<IGroupChangeResponse>> ChangePhotoAsync(ChatCaller caller, UpdateGroupPhotoDto dto)
    {
        if (dto == null || dto.GroupId <= 0)
            return ChatError.Invalid();
        var photoUrl = string.IsNullOrWhiteSpace(dto.PhotoUrl) ? null : dto.PhotoUrl.Trim();
        return await ChangeGroupAsync(caller, dto.GroupId, IsCreator(caller), group => UpdatePhotoAsync(group, photoUrl));
    }

    private static Func<GroupRow, bool> IsCreator(ChatCaller caller) => group => group.CreatedBy == caller.UserId;

    /// <summary>
    /// Locks the group, applies one change and saves the activity message that describes it, all in one
    /// transaction; then publishes the message.
    /// </summary>
    private async Task<ChatResult<IGroupChangeResponse>> ChangeGroupAsync(
        ChatCaller caller,
        int groupId,
        Func<GroupRow, bool> mayChange,
        Func<LockedGroup, Task<ChangeOutcome>> applyChange)
    {
        if (caller.UserId <= 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(groupId, caller.UserId))
            return ChatError.Forbidden;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        // Serializing changes on the group also makes retries and concurrent duplicate requests idempotent.
        var dialect = connection.Dialect();
        var group = await connection.QuerySingleOrDefaultAsync<GroupRow>($@"
            SELECT ProductId, CreatedBy, IsGroup, Name, PhotoUrl
            FROM dbo.ChatGroups{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id = @GroupId AND IsActive = 1{dialect.ForUpdate()}", new { GroupId = groupId }, transaction);
        if (group == null)
            return ChatError.NotFound();
        // Read after the wait for the group, so that a right taken away meanwhile no longer counts.
        group.IsAdmin = await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.ChatGroupMembers
                WHERE GroupId = @GroupId AND UserId = @ActorId AND IsAdmin = 1) THEN 1 ELSE 0 END AS bit)",
            new { GroupId = groupId, ActorId = caller.UserId }, transaction);
        if (!group.IsGroup)
            return ChatError.Invalid("Only group conversations can be changed.");
        if (!mayChange(group))
            return ChatError.Forbidden;

        var outcome = await applyChange(new LockedGroup(connection, transaction, groupId, group));
        if (outcome.Error is not null)
            return outcome.Error;
        if (outcome.Unchanged is not null)
            return ChatResult<IGroupChangeResponse>.Success(outcome.Unchanged);

        var change = outcome.Change!;
        var actor = await userDisplay.GetUserDisplayInfoAsync(caller.UserId);
        var content = JsonSerializer.Serialize(new
        {
            type = "group_activity",
            activity = new
            {
                action = change.Action,
                actorName = actor.DisplayName,
                memberName = change.MemberName,
                oldName = change.OldName,
                newName = change.NewName
            }
        });
        var timestamp = TurkeyTime.Now;
        var messageId = await connection.ExecuteScalarAsync<int>(ChatShareMessages.InsertSql(dialect) + dialect.ReturnIdentity(),
            new { GroupId = groupId, caller.UserId, Message = content, SentAt = timestamp }, transaction);
        await transaction.CommitAsync();

        // Publish only committed changes. A disconnected client can recover the persisted message from history.
        try
        {
            await realtime.PublishGroupActivityAsync(chatQueries,
                new GroupActivityMessage(messageId, group.ProductId, groupId, caller.UserId, actor, content, timestamp));
        }
        catch (Exception exception)
        {
            logger.LogWarning("FailureType={FailureType} Group {GroupId} changed but its realtime notification could not be delivered", FailureCode.Of(exception), groupId);
        }
        return ChatResult<IGroupChangeResponse>.Success(new GroupChangedResponse(groupId, change.GroupName, change.PhotoUrl));
    }

    private async Task<ChangeOutcome> InsertMemberAsync(LockedGroup group, int memberId)
    {
        if (!await ChatUserQueries.IsProductUserAsync(_database, group.Row.ProductId, memberId))
            return new(Error: ChatError.Invalid("The user must belong to this product."));
        var insertedRows = await group.Connection.ExecuteAsync($@"
                INSERT INTO dbo.ChatGroupMembers (GroupId, UserId, JoinedAt, IsAdmin)
                SELECT @GroupId, @MemberId, {TurkeySqlTime.Now}, 0
                WHERE NOT EXISTS (SELECT 1 FROM dbo.ChatGroupMembers WHERE GroupId = @GroupId AND UserId = @MemberId)",
            new { GroupId = group.Id, MemberId = memberId }, group.Transaction);
        if (insertedRows == 0)
            return new(Unchanged: new GroupMemberUnchangedResponse(group.Id));

        var member = await userDisplay.GetUserDisplayInfoAsync(memberId);
        return new(Change: new("member_added", group.Row.Name, group.Row.PhotoUrl, MemberName: member.DisplayName));
    }

    private static async Task<ChangeOutcome> UpdateNameAsync(LockedGroup group, string name)
    {
        if (group.Row.Name == name)
            return new(Unchanged: new GroupNameUnchangedResponse(group.Id, group.Row.Name));
        await group.Connection.ExecuteAsync("UPDATE dbo.ChatGroups SET Name = @Value WHERE Id = @GroupId",
            new { Value = name, GroupId = group.Id }, group.Transaction);
        return new(Change: new("group_renamed", name, group.Row.PhotoUrl, OldName: group.Row.Name, NewName: name));
    }

    private static async Task<ChangeOutcome> UpdatePhotoAsync(LockedGroup group, string? photoUrl)
    {
        if (group.Row.PhotoUrl == photoUrl)
            return new(Unchanged: new GroupPhotoUnchangedResponse(group.Id, group.Row.PhotoUrl));
        await group.Connection.ExecuteAsync("UPDATE dbo.ChatGroups SET PhotoUrl = @Value WHERE Id = @GroupId",
            new { Value = photoUrl, GroupId = group.Id }, group.Transaction);
        return new(Change: new(photoUrl == null ? "group_photo_removed" : "group_photo_changed", group.Row.Name, photoUrl));
    }

    /// <summary>Exactly one of the three is set.</summary>
    private sealed record ChangeOutcome(ChatError? Error = null, IGroupChangeResponse? Unchanged = null, AppliedChange? Change = null);

    /// <summary>The recorded activity, with the group's name and photo as they are after the change.</summary>
    private sealed record AppliedChange(
        string Action, string GroupName, string? PhotoUrl, string? MemberName = null, string? OldName = null, string? NewName = null);

    private sealed record LockedGroup(DbConnection Connection, DbTransaction Transaction, int Id, GroupRow Row);

    private sealed class GroupRow
    {
        public int ProductId { get; set; }
        public int CreatedBy { get; set; }
        public bool IsGroup { get; set; }
        public bool IsAdmin { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
    }
}
