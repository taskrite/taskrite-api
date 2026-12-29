namespace TaskRite.Api.Application.DeliveryControl.Models;

public sealed class CreateDeliveryFollowup
{
    public string WorkType { get; init; } = "";
    public int WorkId { get; init; }
    public Guid OperationId { get; init; }
}

public sealed class DeliveryFollowupAction
{
    public Guid OperationId { get; init; }
    public string? Text { get; init; }
}

public sealed class DeliveryFollowup
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string WorkType { get; set; } = "";
    public int WorkId { get; set; }
    public int RequestedByUserId { get; set; }
    public int RequestedToUserId { get; set; }
    public Guid OperationId { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? LastReminderAt { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public int? ResponseReferenceId { get; set; }
    public string? ResponseText { get; set; }
    public string Status { get; set; } = "awaitingResponse";
    public string? CancellationReason { get; set; }
}

public sealed class DeliveryFollowupException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
}
