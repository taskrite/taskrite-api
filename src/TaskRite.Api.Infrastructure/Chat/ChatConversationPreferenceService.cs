using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatConversationPreferenceService(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IProductAccessService productAccess,
    IWorkItemAccessService workItemAccess,
    IChatMutationRepository chatMutations) : IChatConversationPreferenceService
{
    private const int MaxPinnedConversations = 7;
    private const string InvalidData = "Invalid data.";
    private const string TooManyPins = "At most 7 conversations can be pinned.";

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<ChatResult<ConversationPinResponse>> PinAsync(ChatCaller caller, int conversationId, PinConversationRequestDto dto)
    {
        if (conversationId <= 0 || dto == null || dto.ProductId <= 0)
            return ChatError.Invalid(InvalidData);
        var userId = caller.UserId;
        if (userId == 0)
            return ChatError.Unauthorized;
        if (!await productAccess.HasAccessAsync(dto.ProductId, userId))
            return ChatError.Forbidden;
        if (!await workItemAccess.CanAccessChatGroupAsync(conversationId, userId))
            return ChatError.Forbidden;
        if (await workItemAccess.GetChatGroupProductIdAsync(conversationId) != dto.ProductId)
            return ChatError.Invalid("The conversation does not match the product.");

        var otherPinCount = await chatMutations.CountActivePinsExcludingAsync(dto.ProductId, userId, conversationId);
        var existingPin = await chatMutations.GetPinStateAsync(dto.ProductId, userId, conversationId);
        if (existingPin is { IsDeleted: false })
            return new ConversationPinResponse(Success: true, IsPinned: true, existingPin.SortOrder);
        if (otherPinCount >= MaxPinnedConversations)
            return ChatError.Invalid(TooManyPins);

        var sortOrder = await chatMutations.GetNextPinSortOrderAsync(dto.ProductId, userId);
        if (existingPin != null)
            await chatMutations.RevivePinAsync(existingPin.Id, sortOrder, userId);
        else
            await chatMutations.InsertPinAsync(dto.ProductId, userId, conversationId, sortOrder);
        return new ConversationPinResponse(Success: true, IsPinned: true, sortOrder);
    }

    public async Task<ChatResult<ConversationPinResponse>> UnpinAsync(ChatCaller caller, int conversationId)
    {
        if (conversationId <= 0)
            return ChatError.Invalid("Invalid conversation.");
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await workItemAccess.CanAccessChatGroupAsync(conversationId, caller.UserId))
            return ChatError.Forbidden;

        await chatMutations.UnpinAsync(conversationId, caller.UserId);
        return new ConversationPinResponse(Success: true, IsPinned: false);
    }

    public async Task<ChatResult<ApiSuccessDto>> UpdatePinOrderAsync(ChatCaller caller, UpdatePinnedConversationOrderDto dto)
    {
        if (dto == null || dto.ProductId <= 0)
            return ChatError.Invalid(InvalidData);
        if (caller.UserId == 0)
            return ChatError.Unauthorized;
        if (!await productAccess.HasAccessAsync(dto.ProductId, caller.UserId))
            return ChatError.Forbidden;

        var conversationIds = (dto.Items ?? [])
            .Where(item => item.ConversationId > 0)
            .DistinctBy(item => item.ConversationId)
            .OrderBy(item => item.SortOrder)
            .Select(item => item.ConversationId)
            .ToList();
        if (conversationIds.Count > MaxPinnedConversations)
            return ChatError.Invalid(TooManyPins);
        foreach (var conversationId in conversationIds)
            if (!await workItemAccess.CanAccessChatGroupAsync(conversationId, caller.UserId))
                return ChatError.Forbidden;

        await chatMutations.UpdatePinnedOrderAsync(dto.ProductId, caller.UserId, conversationIds);
        return new ApiSuccessDto { success = true };
    }

    public Task<ChatResult<ConversationMuteChange>> MuteAsync(ChatCaller caller, int conversationId, CancellationToken cancellationToken)
        => SetMutedAsync(caller, new ConversationMuteChange(conversationId, IsMuted: true), cancellationToken);

    public Task<ChatResult<ConversationMuteChange>> UnmuteAsync(ChatCaller caller, int conversationId, CancellationToken cancellationToken)
        => SetMutedAsync(caller, new ConversationMuteChange(conversationId, IsMuted: false), cancellationToken);

    private async Task<ChatResult<ConversationMuteChange>> SetMutedAsync(
        ChatCaller caller, ConversationMuteChange change, CancellationToken cancellationToken)
    {
        var userId = caller.UserId;
        var conversationId = change.ConversationId;
        if (userId == 0)
            return ChatError.Unauthorized;
        if (conversationId <= 0 || !await workItemAccess.CanAccessChatGroupAsync(conversationId, userId))
            return ChatError.NotFound("Chat not found.");

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        try
        {
            await connection.ExecuteAsync(change.IsMuted
                ? $@"INSERT INTO dbo.ChatConversationMutes (ConversationId, UserId)
                    SELECT @conversationId, @userId
                    WHERE NOT EXISTS (SELECT 1 FROM dbo.ChatConversationMutes{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE UserId=@userId AND ConversationId=@conversationId)"
                : "DELETE FROM dbo.ChatConversationMutes WHERE UserId=@userId AND ConversationId=@conversationId",
                new { userId, conversationId });
        }
        catch (DbException error) when (error.IsUniqueViolation())
        {
            // Another device muted the conversation at the same moment.
        }

        // The person's other tabs and devices follow along.
        try
        {
            await realtime.Clients.User(userId.ToString()).SendAsync("ConversationMuteChanged", change);
        }
        catch { /* the change is committed; other tabs pick it up on their next load */ }
        return change;
    }
}
