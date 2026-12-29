namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed class RequesterTicketSummary
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Status { get; init; } = "open";
    public string Priority { get; init; } = "medium";
    public DateTime CreatedAt { get; init; }
}

/// <summary>Other requests by the same requester that the viewer can also read.</summary>
public sealed class RequesterHistory
{
    public int RequesterId { get; init; }
    public int TotalCount { get; init; }
    public int OpenCount { get; init; }
    public IReadOnlyList<RequesterTicketSummary> Recent { get; init; } = Array.Empty<RequesterTicketSummary>();
}

public sealed class TicketFollower
{
    public int UserId { get; init; }
    public string Name { get; init; } = string.Empty;
}

public sealed class TicketFollowers
{
    /// <summary>False when the followers schema is not deployed yet; the UI hides the feature.</summary>
    public bool Available { get; init; } = true;
    public bool IsFollowing { get; init; }
    public IReadOnlyList<TicketFollower> Followers { get; init; } = Array.Empty<TicketFollower>();
}
