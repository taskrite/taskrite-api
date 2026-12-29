namespace TaskRite.Api.Application.TimeEntries.Models;

public sealed class CreateTimeEntryDto
{
    public int ProductId { get; set; }
    public string? Project { get; set; }
    public string? Task { get; set; }
    public string? Category { get; set; }
    public double Hours { get; set; }
    public string? Date { get; set; }
    public string? Notes { get; set; }
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public int? TaskId { get; set; }
}

public sealed class UpdateTimeEntryDto
{
    public string? Project { get; set; }
    public string? Task { get; set; }
    public string? Category { get; set; }
    public double Hours { get; set; }
    public string? Date { get; set; }
    public string? Notes { get; set; }
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public int? TaskId { get; set; }
}

public readonly record struct TimeEntryOwnership(int ProductId, int DeveloperId, int CreatedBy, bool Exists);

public sealed class TimeEntryCreateData
{
    public int ProductId { get; set; }
    public string Project { get; set; } = "";
    public string Task { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal Hours { get; set; }
    public DateTime Date { get; set; }
    public string Notes { get; set; } = "";
    public string Developer { get; set; } = "";
    public int DeveloperId { get; set; }
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public int CreatedBy { get; set; }
    public int? TaskId { get; set; }
}

public sealed class TimeEntryUpdateData
{
    public string Project { get; set; } = "";
    public string? Task { get; set; }
    public string? Category { get; set; }
    public decimal Hours { get; set; }
    public DateTime Date { get; set; }
    public string Notes { get; set; } = "";
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public int? TaskId { get; set; }
}

public sealed class CreateTimeEntryResponseDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public int Id { get; set; }
}

public sealed class TimeEntrySuccessResponseDto
{
    public string Message { get; init; } = string.Empty;
    public bool Success { get; init; }
}

public sealed class TimeEntryDto
{
    public int id { get; set; }
    public int productId { get; set; }
    public string project { get; set; } = string.Empty;
    public string task { get; set; } = string.Empty;
    public string category { get; set; } = "development";
    public decimal hours { get; set; }
    public string date { get; set; } = string.Empty;
    public string notes { get; set; } = string.Empty;
    public string developer { get; set; } = string.Empty;
    public int developerId { get; set; }
    public string? developerAvatarUrl { get; set; }
    public string? developerProfileImageUrl { get; set; }
    public string startTime { get; set; } = string.Empty;
    public string endTime { get; set; } = string.Empty;
    public DateTime createdAt { get; set; }
    public int? taskId { get; set; }
}

