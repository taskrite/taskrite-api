using System.Text.Json.Serialization;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.SupportTickets.Models;

public enum SupportTicketListMode
{
    Accessible,
    FromDepartments,
    ToDepartments,
    Scoped
}

public sealed class SupportTicketListRequest
{
    public string Search { get; init; } = "";
    public string Sort { get; init; } = "recently-updated";
    public string Status { get; init; } = "all";
    public IReadOnlyCollection<string> Statuses { get; init; } = Array.Empty<string>();
    public int? DepartmentId { get; init; }
    public string Priority { get; init; } = "all";
    public string Scope { get; init; } = "all-tickets";
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public SupportTicketListMode Mode { get; init; } = SupportTicketListMode.Accessible;
}

public sealed class SupportTicketListResult
{
    public SupportTicketQueueSummary? Summary { get; init; }
    public IReadOnlyCollection<TicketListItemDto> Tickets { get; init; } = Array.Empty<TicketListItemDto>();
    public int TotalCount { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}

public sealed class SupportTicketListQuery
{
    public string Search { get; init; } = "";
    public string Sort { get; init; } = "recently-updated";
    public DateTime Now { get; init; } = TurkeyTime.Now;
    /// <summary>The moments today starts and ends in the installation's time zone, as the database stores them.</summary>
    public DateTime TodayStart { get; init; }
    public DateTime TodayEnd { get; init; }
    public IReadOnlyDictionary<string, SupportTicketSlaPolicy> Policies { get; init; } = new Dictionary<string, SupportTicketSlaPolicy>();
    public string Priority { get; init; } = "all";
    public IReadOnlyCollection<string> Statuses { get; init; } = Array.Empty<string>();
    public IReadOnlyCollection<int> DepartmentIds { get; init; } = Array.Empty<int>();
    public int? ExactDepartmentId { get; init; }
    public SupportTicketListMode Mode { get; init; }
    public string Scope { get; init; } = "all-tickets";
    public int Page { get; init; }
    public int PageSize { get; init; }
    public bool IncludeTotalCount { get; init; }
    public int UserId { get; init; }
}

public sealed class SupportTicketQueueSummary
{
    [JsonIgnore]
    public int FilteredCount { get; set; }
    public int TotalCount { get; set; }
    public int Open { get; set; }
    public int AwaitingResponse { get; set; }
    public int SlaAtRisk { get; set; }
    public int UnverifiableSla { get; set; }
    public int ResolvedToday { get; set; }
    public int AssignedToMe { get; set; }
    public int Unassigned { get; set; }
    public DateTime EvaluatedAt { get; set; }
    public string TimeZone { get; set; } = string.Empty;
}

