namespace TaskRite.Api.Application.Chat;

/// <summary>Query string of GET chat/search.</summary>
public sealed class ChatMessageSearchQuery
{
    public string? Q { get; set; }
    /// <summary>One conversation; leave empty with ProductId to search every conversation of the product.</summary>
    public int? GroupId { get; set; }
    public int? ProductId { get; set; }
    public int? From { get; set; }
    public DateTime? Since { get; set; }
    public DateTime? Until { get; set; }
    public bool MentionsMe { get; set; }
    public bool HasFile { get; set; }
    public bool HasTask { get; set; }
    /// <summary>all, messages, files or tasks: which results are listed (counts always cover every type).</summary>
    public string? Kind { get; set; }
    /// <summary>newest (default) or oldest.</summary>
    public string? Sort { get; set; }
}
