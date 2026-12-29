using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ChatController(
    IChatConversationService conversations,
    IChatConversationPreferenceService preferences,
    IChatGroupService groups,
    IChatGroupActivityService groupActivity,
    IChatMessageService messages,
    IChatMessageSender messageSender,
    IChatMessagePinService messagePins,
    IChatMessageSearchService messageSearch,
    IChatReactionService reactions,
    IChatPollService polls,
    IChatTaskShareService taskShares,
    IChatSupportTicketShareService ticketShares) : ControllerBase
{
    private ChatCaller Caller => ChatCaller.From(User);

    private CancellationToken RequestAborted => HttpContext.RequestAborted;

    [HttpGet("all-users/{productId}")]
    public async Task<IActionResult> GetAllUsersForProduct(int productId)
        => this.ToActionResult(await conversations.GetProductUsersAsync(Caller, productId));

    [HttpGet("groups/{productId}")]
    public async Task<IActionResult> GetGroups(int productId)
        => this.ToActionResult(await conversations.GetConversationsAsync(Caller, productId, RequestAborted));

    [HttpGet("conversations/pinned/{productId}")]
    public async Task<IActionResult> GetPinnedConversations(int productId)
        => this.ToActionResult(await conversations.GetPinnedConversationsAsync(Caller, productId, RequestAborted));

    [HttpGet("conversations/{groupId}/shared-items")]
    public async Task<IActionResult> GetConversationSharedItems(int groupId)
        => this.ToActionResult(await conversations.GetSharedItemsAsync(Caller, groupId, RequestAborted));

    [HttpPost("conversations/{conversationId}/pin")]
    public async Task<IActionResult> PinConversation(int conversationId, [FromBody] PinConversationRequestDto dto)
        => this.ToActionResult(await preferences.PinAsync(Caller, conversationId, dto));

    [HttpDelete("conversations/{conversationId}/pin")]
    public async Task<IActionResult> UnpinConversation(int conversationId)
        => this.ToActionResult(await preferences.UnpinAsync(Caller, conversationId));

    [HttpPut("conversations/pinned/order")]
    public async Task<IActionResult> UpdatePinnedConversationOrder([FromBody] UpdatePinnedConversationOrderDto dto)
        => this.ToActionResult(await preferences.UpdatePinOrderAsync(Caller, dto));

    [HttpGet("group-members/{groupId}")]
    public async Task<IActionResult> GetGroupMembers(int groupId)
        => this.ToActionResult(await conversations.GetMembersAsync(Caller, groupId, RequestAborted));

    [HttpPost("groups/{groupId}/mark-read")]
    public async Task<IActionResult> MarkConversationAsRead(int groupId)
        => this.ToActionResult(await conversations.MarkAsReadAsync(Caller, groupId));

    [HttpGet("messages/{groupId}")]
    public async Task<IActionResult> GetMessages(int groupId, [FromQuery] int? beforeMessageId = null, [FromQuery] int pageSize = 50)
        => this.ToActionResult(await messages.GetMessagesAsync(Caller, groupId, beforeMessageId, pageSize));

    [HttpPost("send-message")]
    public async Task<IActionResult> SendMessage([FromBody] SendMessageDto dto)
    {
        var outcome = await messageSender.SendAsync(Caller, dto, RequestAborted);
        if (outcome.Durability is not null)
            Response.Headers["Chat-Message-Durability"] = outcome.Durability;
        if (outcome.Replayed is { } replayed)
            Response.Headers["Chat-Message-Replayed"] = replayed ? "true" : "false";
        return this.ToActionResult(outcome.Result);
    }

    [HttpPut("messages/{messageId:int}")]
    public async Task<IActionResult> EditMessage(int messageId, [FromBody] EditChatMessageDto dto)
        => this.ToActionResult(await messages.EditAsync(Caller, messageId, dto));

    [HttpDelete("messages/{messageId:int}")]
    public async Task<IActionResult> DeleteMessage(int messageId)
        => this.ToActionResult(await messages.DeleteAsync(Caller, messageId));

    [HttpGet("conversations/{groupId:int}/pinned-messages")]
    public async Task<IActionResult> GetPinnedMessages(int groupId)
        => this.ToActionResult(await messagePins.GetPinnedMessagesAsync(Caller, groupId, RequestAborted));

    [HttpPost("messages/{messageId:int}/pin")]
    public async Task<IActionResult> PinMessage(int messageId)
        => this.ToActionResult(await messagePins.PinAsync(Caller, messageId, RequestAborted));

    [HttpDelete("messages/{messageId:int}/pin")]
    public async Task<IActionResult> UnpinMessage(int messageId)
        => this.ToActionResult(await messagePins.UnpinAsync(Caller, messageId, RequestAborted));

    [HttpPost("conversations/{conversationId:int}/mute")]
    public async Task<IActionResult> MuteConversation(int conversationId)
        => this.ToActionResult(await preferences.MuteAsync(Caller, conversationId, RequestAborted));

    [HttpDelete("conversations/{conversationId:int}/mute")]
    public async Task<IActionResult> UnmuteConversation(int conversationId)
        => this.ToActionResult(await preferences.UnmuteAsync(Caller, conversationId, RequestAborted));

    [HttpGet("search")]
    public async Task<IActionResult> SearchMessages([FromQuery] ChatMessageSearchQuery query)
        => this.ToActionResult(await messageSearch.SearchAsync(Caller, query, RequestAborted));

    [HttpPost("conversations/{groupId:int}/description")]
    public async Task<IActionResult> UpdateGroupDescription(int groupId, [FromBody] UpdateGroupDescriptionDto? dto)
        => this.ToActionResult(await groups.UpdateDescriptionAsync(Caller, groupId, dto, RequestAborted));

    [HttpDelete("conversations/{groupId:int}")]
    public async Task<IActionResult> DeleteGroup(int groupId)
        => this.ToActionResult(await groups.DeleteGroupAsync(Caller, groupId, RequestAborted));

    [HttpPost("create-direct-group")]
    public async Task<IActionResult> CreateDirectGroup([FromBody] CreateDirectGroupDto dto)
        => CreationResult(await groups.CreateDirectConversationAsync(Caller, dto));

    [HttpPost("create-group")]
    public async Task<IActionResult> CreateGroup([FromBody] CreateGroupDto dto)
        => CreationResult(await groups.CreateGroupAsync(Caller, dto));

    [HttpPost("add-member")]
    public async Task<IActionResult> AddMember([FromBody] AddMemberDto dto)
        => this.ToActionResult(await groupActivity.AddMemberAsync(Caller, dto));

    [HttpPost("update-group-name")]
    public async Task<IActionResult> UpdateGroupName([FromBody] UpdateGroupNameDto dto)
        => this.ToActionResult(await groupActivity.RenameAsync(Caller, dto));

    [HttpPost("update-group-photo")]
    public async Task<IActionResult> UpdateGroupPhoto([FromBody] UpdateGroupPhotoDto dto)
        => this.ToActionResult(await groupActivity.ChangePhotoAsync(Caller, dto));

    [HttpPost("remove-member")]
    public async Task<IActionResult> RemoveMember([FromBody] RemoveMemberDto dto)
        => this.ToActionResult(await groups.RemoveMemberAsync(Caller, dto));

    [HttpGet("tasks/{productId}")]
    public async Task<IActionResult> GetTasksForProduct(int productId, [FromQuery] string search = "")
        => this.ToActionResult(await taskShares.FindTasksAsync(Caller, productId, search));

    [HttpGet("task/{taskId}")]
    public async Task<IActionResult> GetTaskById(int taskId)
        => this.ToActionResult(await taskShares.GetTaskAsync(Caller, taskId));

    [HttpPost("send-task-message")]
    public async Task<IActionResult> SendTaskMessage([FromBody] SendTaskMessageDto dto)
        => this.ToActionResult(await taskShares.ShareAsync(Caller, dto));

    [HttpGet("chat-support-tickets/{productId}")]
    public async Task<IActionResult> GetSupportTicketsForProduct(int productId, [FromQuery] string search = "")
        => this.ToActionResult(await ticketShares.FindTicketsAsync(Caller, productId, search));

    [HttpGet("chat-support-ticket/{ticketId}")]
    public async Task<IActionResult> GetSupportTicketById(int ticketId)
        => this.ToActionResult(await ticketShares.GetTicketAsync(Caller, ticketId));

    [HttpPost("chat-send-support-ticket-message")]
    public async Task<IActionResult> SendSupportTicketMessage([FromBody] SendSupportTicketMessageDto dto)
        => this.ToActionResult(await ticketShares.ShareAsync(Caller, dto));

    [HttpPost("toggle-reaction")]
    public async Task<IActionResult> ToggleReaction([FromBody] ToggleReactionDto dto)
        => this.ToActionResult(await reactions.ToggleAsync(Caller, dto));

    [HttpGet("message-reactions/{messageId}")]
    public async Task<IActionResult> GetMessageReactions(int messageId)
        => this.ToActionResult(await reactions.GetReactionsAsync(Caller, messageId));

    [HttpPost("create-poll")]
    public async Task<IActionResult> CreatePoll([FromBody] CreatePollDto dto)
        => this.ToActionResult(await polls.CreateAsync(Caller, dto));

    [HttpGet("poll/{pollId}")]
    public async Task<IActionResult> GetPoll(int pollId)
        => this.ToActionResult(await polls.GetAsync(Caller, pollId));

    [HttpGet("polls/{groupId}")]
    public async Task<IActionResult> GetGroupPolls(int groupId)
        => this.ToActionResult(await polls.GetGroupPollsAsync(Caller, groupId));

    [HttpPost("vote-poll")]
    public async Task<IActionResult> VotePoll([FromBody] VotePollDto dto)
        => this.ToActionResult(await polls.VoteAsync(Caller, dto));

    [HttpPost("remove-poll-vote")]
    public async Task<IActionResult> RemovePollVote([FromBody] RemovePollVoteDto dto)
        => this.ToActionResult(await polls.RemoveVoteAsync(Caller, dto));

    // A group that could not be created is reported as { message, error }, unlike every other chat error.
    private IActionResult CreationResult<T>(ChatResult<T> result)
        => result.Error is { Kind: ChatErrorKind.Unexpected } error
            ? StatusCode((int)error.Kind, new ErrorResponseDto { Message = error.Message! })
            : this.ToActionResult(result);
}
