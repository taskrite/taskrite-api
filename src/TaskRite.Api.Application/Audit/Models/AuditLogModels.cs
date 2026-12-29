using System.Text.Json;

namespace TaskRite.Api.Application.Audit.Models;

public sealed class AuditLogEntryRequest
{
    public int ProductId { get; set; }
    public int? DepartmentId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? EntityDisplayName { get; set; }
    public int? TargetUserId { get; set; }
    public string? TargetDisplayNameSnapshot { get; set; }
    public string? Description { get; set; }
    public IDictionary<string, object?>? OldValues { get; set; }
    public IDictionary<string, object?>? NewValues { get; set; }
    public IReadOnlyCollection<string>? ChangedFields { get; set; }
    public IDictionary<string, object?>? Metadata { get; set; }
    public string Severity { get; set; } = "Info";
    public bool IsSuccess { get; set; } = true;
    public string? FailureReason { get; set; }
}

public sealed class AuditLogRecord
{
    public long Id { get; set; }
    public int ProductId { get; set; }
    public int? DepartmentId { get; set; }
    public int ActorUserId { get; set; }
    public string ActorDisplayNameSnapshot { get; set; } = string.Empty;
    public string ActorUsernameSnapshot { get; set; } = string.Empty;
    public string? ActorEmailSnapshot { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? EntityDisplayName { get; set; }
    public int? TargetUserId { get; set; }
    public string? TargetDisplayNameSnapshot { get; set; }
    public string? Description { get; set; }
    public string? OldValuesJson { get; set; }
    public string? NewValuesJson { get; set; }
    public string? ChangedFieldsJson { get; set; }
    public string? MetadataJson { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? CorrelationId { get; set; }
    public string? RequestId { get; set; }
    public string? ActorAvatarUrl { get; set; }
    public string? ActorProfileImageUrl { get; set; }
    public string? TargetAvatarUrl { get; set; }
    public string? TargetProfileImageUrl { get; set; }
    public string Source { get; set; } = "Backend";
    public string Severity { get; set; } = "Info";
    public bool IsSuccess { get; set; } = true;
    public string? FailureReason { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class AuditUserSnapshot
{
    public int UserId { get; set; }
    public string DisplayName { get; set; } = "User";
    public string Username { get; set; } = string.Empty;
    public string? Email { get; set; }
}

public sealed class ProductAuditLogQuery
{
    public int ProductId { get; set; }
    public int? DepartmentId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public string? Search { get; set; }
    public string? Action { get; set; }
    public string? EntityType { get; set; }
    public int? ActorUserId { get; set; }
    public int? TargetUserId { get; set; }
    public string? Severity { get; set; }
    public bool? IsSuccess { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? SortDirection { get; set; }
}

public class ProductAuditLogListItemDto
{
    public long Id { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public int? DepartmentId { get; set; }
    public string? EntityId { get; set; }
    public string? EntityDisplayName { get; set; }
    public int ActorUserId { get; set; }
    public string ActorDisplayName { get; set; } = string.Empty;
    public string? ActorAvatarUrl { get; set; }
    public string? ActorProfileImageUrl { get; set; }
    public int? TargetUserId { get; set; }
    public string? TargetDisplayName { get; set; }
    public string? TargetAvatarUrl { get; set; }
    public string? TargetProfileImageUrl { get; set; }
    public string? Description { get; set; }
    public string Severity { get; set; } = "Info";
    public bool IsSuccess { get; set; }
    public DateTime CreatedAt { get; set; }
    public int ChangedFieldCount { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class ProductAuditLogDetailDto : ProductAuditLogListItemDto
{
    public JsonElement? OldValues { get; set; }
    public JsonElement? NewValues { get; set; }
    public IReadOnlyCollection<string> ChangedFields { get; set; } = Array.Empty<string>();
    public JsonElement? Metadata { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? RequestId { get; set; }
    public string? FailureReason { get; set; }
    public string Source { get; set; } = "Backend";
}

public sealed class AuditSummaryDto
{
    public int TotalEvents { get; set; }
    public int CriticalEvents { get; set; }
    public int FailedEvents { get; set; }
    public int UniqueActors { get; set; }
    public int ChangesThisWeek { get; set; }
    public DateTime? LastActivity { get; set; }
    public DateTime? LastEventAt { get; set; }
}

public sealed class PagedAuditLogResultDto
{
    public IReadOnlyCollection<ProductAuditLogListItemDto> Items { get; set; } = Array.Empty<ProductAuditLogListItemDto>();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
    public AuditSummaryDto Summary { get; set; } = new();
}

