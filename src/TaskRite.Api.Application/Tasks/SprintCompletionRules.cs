using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

/// <summary>What a request to close a sprint must contain before storage is opened.</summary>
public static class SprintCompletionRules
{
    /// <summary>Unfinished tasks stay members of the closed sprint.</summary>
    public const string KeepInSprint = "keep";
    /// <summary>Unfinished tasks leave the closed sprint and join no other.</summary>
    public const string MoveToBacklog = "backlog";
    /// <summary>Unfinished tasks move to <see cref="CompleteSprintRequest.TargetSprintId"/>.</summary>
    public const string MoveToSprint = "sprint";

    private const int MaxIdempotencyKeyLength = 100;

    public static bool IsWellFormed(int sprintId, CompleteSprintRequest request) =>
        request.UnfinishedDisposition is KeepInSprint or MoveToBacklog or MoveToSprint
        && request.ExpectedSprintRevision is not < 0
        && IsValidIdempotencyKey(request.IdempotencyKey)
        && IsValidTarget(sprintId, request);

    /// <summary>
    /// The original contract closed a sprint with no body and kept every task in place. Only that form is accepted
    /// without revisions; any newer option needs them.
    /// </summary>
    public static bool RequiresRevisions(CompleteSprintRequest request) =>
        request.UnfinishedDisposition != KeepInSprint
        || request.IdempotencyKey is not null
        || request.ExpectedSprintRevision is not null;

    public static bool HasRevisions(CompleteSprintRequest request) =>
        request.ExpectedSprintRevision is not null
        && !string.IsNullOrWhiteSpace(request.IdempotencyKey)
        && request.ExpectedTaskRevisions is not null;

    private static bool IsValidIdempotencyKey(string? key) =>
        key is null || key.Length <= MaxIdempotencyKeyLength && key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-');

    private static bool IsValidTarget(int sprintId, CompleteSprintRequest request) =>
        request.UnfinishedDisposition == MoveToSprint
            ? request.TargetSprintId > 0 && request.TargetSprintId != sprintId
            : request.TargetSprintId is null;
}
