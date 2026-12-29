namespace TaskRite.Api.Application.Chat.Models;

public sealed class ToggleReactionDto
{
    public int MessageId { get; set; }
    public string Emoji { get; set; } = string.Empty;
}

public sealed class SendSupportTicketMessageDto
{
    public int GroupId { get; set; }
    public int TicketId { get; set; }
}

public sealed class SendTaskMessageDto
{
    public int GroupId { get; set; }
    public int TaskId { get; set; }
}

public sealed class CreateGroupDto
{
    public string Name { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public List<int> UserIds { get; set; } = new();
}

public sealed class AddMemberDto
{
    public int GroupId { get; set; }
    public int UserId { get; set; }
}

public sealed class RemoveMemberDto
{
    public int GroupId { get; set; }
    public int UserId { get; set; }
}

public sealed class SendMessageDto
{
    public int GroupId { get; set; }
    public string Message { get; set; } = string.Empty;
    public int? ReplyToMessageId { get; set; }
    public string? ClientMessageId { get; set; }
    public int? IdempotencyVersion { get; set; }
    /// <summary>A thread reply that should not also appear in the conversation.</summary>
    public bool ThreadOnly { get; set; }
}

public sealed class EditChatMessageDto
{
    public string Message { get; set; } = string.Empty;
}

public sealed class CreateDirectGroupDto
{
    public int ProductId { get; set; }
    public List<string> Usernames { get; set; } = new();
}

public sealed class UpdateGroupNameDto
{
    public int GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class UpdateGroupPhotoDto
{
    public int GroupId { get; set; }
    public string? PhotoUrl { get; set; }
}

public sealed class PinConversationRequestDto
{
    public int ProductId { get; set; }
}

public sealed class UpdatePinnedConversationOrderItemDto
{
    public int ConversationId { get; set; }
    public int SortOrder { get; set; }
}

public sealed class UpdatePinnedConversationOrderDto
{
    public int ProductId { get; set; }
    public List<UpdatePinnedConversationOrderItemDto> Items { get; set; } = new();
}

public sealed class CreatePollDto
{
    public int GroupId { get; set; }
    public string Question { get; set; } = "";
    public List<string> Options { get; set; } = new();
    public DateTime? ExpiresAt { get; set; }
}

public sealed class VotePollDto
{
    public int PollId { get; set; }
    public int OptionId { get; set; }
}

public sealed class RemovePollVoteDto
{
    public int PollId { get; set; }
}

