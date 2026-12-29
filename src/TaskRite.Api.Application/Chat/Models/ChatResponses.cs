using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Chat.Models;

public class TicketDataResponseDto<T>
{
    public T? TicketData { get; set; }
}

public class ChatMessageResponseDto
{
    public string id { get; set; } = "";
    public int groupId { get; set; }
    public int userId { get; set; }
    public string username { get; set; } = "";
    public string? clientMessageId { get; set; }
    public string? name { get; set; }
    public string? surname { get; set; }
    public string message { get; set; } = "";
    public DateTime sentAt { get; set; }
    public string? avatarUrl { get; set; }
    public int? replyToMessageId { get; set; }
    public string? replyToMessage { get; set; }
    public string? replyToUsername { get; set; }
    public string? replyToName { get; set; }
    public string? replyToSurname { get; set; }
    public string? replyToAvatarUrl { get; set; }
    public bool isRead { get; set; }
    /// <summary>Your own message: how many other people have read it.</summary>
    public int readCount { get; set; }
    /// <summary>A thread reply kept out of the conversation's message list.</summary>
    public bool threadOnly { get; set; }
    /// <summary>Set when the author edited the message.</summary>
    public DateTime? editedAt { get; set; }
    /// <summary>Set when the author deleted the message; its text is then empty.</summary>
    public DateTime? deletedAt { get; set; }
    public List<ReactionSummaryDto> reactions { get; set; } = new();
}

public class UserListItemDto
{
    public int id { get; set; }
    public string username { get; set; } = "";
    public string? mail { get; set; }
    public string? name { get; set; }
    public string? surname { get; set; }
    public string? avatarUrl { get; set; }
}

public class MemberListItemDto
{
    public int userId { get; set; }
    public string username { get; set; } = "";
    public DateTime joinedAt { get; set; }
    public string? name { get; set; }
    public string? surname { get; set; }
    public string? avatarUrl { get; set; }
}

public class CreateGroupWithUsersDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<string> Users { get; set; } = new();
}

public class CreateGroupResponseDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int CreatedBy { get; set; }
}

public class GroupListItemDto
{
    public int id { get; set; }
    public string name { get; set; } = "";
    public int productId { get; set; }
    public int createdBy { get; set; }
    public DateTime createdAt { get; set; }
    public bool isGroup { get; set; }
    public string? lastMessage { get; set; }
    public DateTime? lastMessageSentAt { get; set; }
    public string? lastMessageUsername { get; set; }
    public int unreadCount { get; set; }
    public bool isPinned { get; set; }
    public int? pinOrder { get; set; }
    public bool hasMention { get; set; }
    /// <summary>The caller muted this conversation: unread still counts, but no alerts.</summary>
    public bool isMuted { get; set; }
    /// <summary>Group conversations: the "About" text, when one was written.</summary>
    public string? description { get; set; }
    public int memberCount { get; set; }
    public string? photoUrl { get; set; }
    public List<MemberListItemDto> users { get; set; } = new();
}

public class ReactionSummaryDto
{
    public string emoji { get; set; } = "";
    public int count { get; set; }
    public List<string> users { get; set; } = new();
    public bool hasReacted { get; set; }
}

public class ConversationSharedItemsDto
{
    public List<ConversationSharedTaskDto> tasks { get; set; } = new();
    public List<ConversationSharedTicketDto> tickets { get; set; } = new();
}

public class ConversationSharedTaskDto : TaskListItemDto
{
    public DateTime sharedAt { get; set; }
    public string? sharedByUsername { get; set; }
    public string? sharedByName { get; set; }
    public int sharedMessageId { get; set; }
}

public class ConversationSharedTicketDto : SharedTicketDto
{
    public DateTime sharedAt { get; set; }
    public string? sharedByUsername { get; set; }
    public string? sharedByName { get; set; }
    public int sharedMessageId { get; set; }
}

public class ReactionUpdatedDto
{
    [JsonPropertyName("messageId")]
    public string MessageId { get; set; } = string.Empty;

    [JsonPropertyName("emoji")]
    public string Emoji { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;
}

public class SharedTicketDto
{
    public int id { get; set; }
    public string title { get; set; } = "";
    public string description { get; set; } = "";
    public string status { get; set; } = "open";
    public string priority { get; set; } = "medium";
    public string fromDepartment { get; set; } = "";
    public string toDepartment { get; set; } = "";
    public string createdBy { get; set; } = "";
    public string assignedTo { get; set; } = "";
    public DateTime createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
}

public class TicketSummaryDto
{
    public int id { get; set; }
    public string title { get; set; } = "";
    public string description { get; set; } = "";
    public string status { get; set; } = "";
    public string priority { get; set; } = "";
    public string fromDepartment { get; set; } = "";
    public string toDepartment { get; set; } = "";
    public string createdBy { get; set; } = "";
    public string assignedTo { get; set; } = "";
    public DateTime createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
}

public class TaskListItemDto
{
    public int taskId { get; set; }
    public int? taskOwner { get; set; }
    public string title { get; set; } = "";
    public string priority { get; set; } = "";
    public DateTime? dueDate { get; set; }
    public string statusText { get; set; } = "";
    public string assignedTo { get; set; } = "";
    public string statusColumn { get; set; } = "";
}

public class TaskDetailDto
{
    public int taskId { get; set; }
    public int? taskOwner { get; set; }
    public string title { get; set; } = "";
    public string priority { get; set; } = "";
    public DateTime? dueDate { get; set; }
    public string statusText { get; set; } = "";
    public string assignedTo { get; set; } = "";
    public string statusColumn { get; set; } = "";
    public string description { get; set; } = "";
}

public class TaskResponseDto
{
    public bool Success { get; set; }
    public object? TaskData { get; set; }
}
