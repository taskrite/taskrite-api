
namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed class SupportTicketDetailResult
{
    public SupportTicketDetailDto Ticket { get; init; } = new();
    public IReadOnlyCollection<TicketResponseDto> Responses { get; init; } = Array.Empty<TicketResponseDto>();
    public IReadOnlyCollection<TicketAttachmentDto> Attachments { get; init; } = Array.Empty<TicketAttachmentDto>();
    public IReadOnlyCollection<LinkedTaskDto> LinkedTasks { get; init; } = Array.Empty<LinkedTaskDto>();
}

public sealed class SupportTicketSlaPolicy
{
    public string Priority { get; set; } = "medium";
    public int FirstResponseMinutes { get; set; }
    public int ResolutionMinutes { get; set; }
}

