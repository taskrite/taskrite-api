using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.SupportTickets.Models;

public class CreateTicketResponseDto
{
    public int Id { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class CreateTicketResponseResponseDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }
}

public class TicketDetailDto
{
    public int id { get; set; }
    public string title { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public string status { get; set; } = string.Empty;
    public string priority { get; set; } = string.Empty;
    public int fromDepartmentId { get; set; }
    public int toDepartmentId { get; set; }
    public string? fromDepartment { get; set; }
    public string? toDepartment { get; set; }
    public string createdBy { get; set; } = string.Empty;
    public string assignedTo { get; set; } = string.Empty;
    public DateTime createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
}

public class HistoryResponseDto<T>
{
    public List<T> history { get; set; } = new();
}

public class TicketHistoryItemDto
{
    public int id { get; set; }
    public string actionType { get; set; } = string.Empty;
    public string? fieldChanged { get; set; }
    public string? oldValue { get; set; }
    public string? newValue { get; set; }
    public int actorUserId { get; set; }
    public string actorName { get; set; } = string.Empty;
    public string? actorDepartment { get; set; }
    public string? notes { get; set; }
    public DateTime createdAt { get; set; }
}

public class TicketListItemDto
{
    public int id { get; set; }
    public string title { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public string status { get; set; } = string.Empty;
    public string priority { get; set; } = string.Empty;
    public int fromDepartmentId { get; set; }
    public int toDepartmentId { get; set; }
    public string? fromDepartment { get; set; }
    public string? toDepartment { get; set; }
    public TicketUserMiniDto createdBy { get; set; } = new();
    public TicketUserMiniDto? assignedTo { get; set; }
    public DateTime createdAt { get; set; }
    public DateTime updatedAt { get; set; }
    public DateTime? completedAt { get; set; }
    public int responseCount { get; set; }
    public int attachmentCount { get; set; }
    [JsonIgnore]
    public DateTime? FirstOperationalResponseAt { get; set; }
    public TicketSlaDto? sla { get; set; }
}

public class TicketListResponseDto
{
    public List<TicketListItemDto> tickets { get; set; } = new();
    public int totalCount { get; set; }
    public int page { get; set; }
    public int pageSize { get; set; }
}

public class SupportTicketDetailDto
{
    public int id { get; set; }
    public string title { get; set; } = "";
    public string description { get; set; } = "";
    public string status { get; set; } = "";
    public string priority { get; set; } = "";
    public int fromDepartment { get; set; }
    public int toDepartment { get; set; }
    public TicketUserDto createdBy { get; set; } = new();
    public TicketUserDto? assignedTo { get; set; }
    public DateTime createdAt { get; set; }
    public DateTime updatedAt { get; set; }
    public DateTime? completedAt { get; set; }
    [JsonIgnore]
    public DateTime? FirstOperationalResponseAt { get; set; }
    public TicketSlaDto? sla { get; set; }
}

public class TicketResponseDto
{
    public int id { get; set; }
    public string content { get; set; } = "";
    public bool isAutomated { get; set; }
    public string origin { get; set; } = "human";
    public TicketUserDto author { get; set; } = new();
    public DateTime createdAt { get; set; }
}

public class TicketAttachmentDto
{
    public int id { get; set; }
    public string name { get; set; } = "";
    public string size { get; set; } = "";
    public string url { get; set; } = "";
}

public class TicketSlaDto
{
    // Additive v2 semantics. False legacy breach flags mean no proven breach, not proof of met.
    public int contractVersion { get; set; } = 2;
    public bool isVerifiable { get; set; } = true;
    public string? unverifiableReason { get; set; }
    public string firstResponseOutcome { get; set; } = "pending";
    public string resolutionOutcome { get; set; } = "pending";
    public bool isActiveRisk { get; set; }
    public bool isHistoricalBreach { get; set; }
    public DateTime evaluatedAt { get; set; }
    public DateTime? firstResponseAt { get; set; }
    public int? firstResponseRemainingMinutes { get; set; }
    public int? firstResponseOverdueMinutes { get; set; }
    public int? resolutionRemainingMinutes { get; set; }
    public int? resolutionOverdueMinutes { get; set; }
    public string status { get; set; } = "on-track";
    public string riskLevel { get; set; } = "low";
    public bool firstResponseBreached { get; set; }
    public bool resolutionBreached { get; set; }
    public bool hasFirstResponse { get; set; }
    public DateTime firstResponseDueAt { get; set; }
    public DateTime resolutionDueAt { get; set; }
    public int firstResponseTargetMinutes { get; set; }
    public int resolutionTargetMinutes { get; set; }
    public int remainingMinutes { get; set; }
    public int elapsedMinutes { get; set; }
    public int progressPercent { get; set; }
    public string reason { get; set; } = "";
}

public class TicketUserDto
{
    public int id { get; set; }
    public string name { get; set; } = "";
    public string department { get; set; } = "";
    public string? avatarUrl { get; set; }
    public string? profileImageUrl { get; set; }
}

public class TicketUserMiniDto
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public string? department { get; set; }
    public string? avatarUrl { get; set; }
    public string? profileImageUrl { get; set; }
}
