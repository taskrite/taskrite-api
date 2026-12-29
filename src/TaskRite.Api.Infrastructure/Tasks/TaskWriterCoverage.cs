namespace TaskRite.Api.Infrastructure.Tasks;

public sealed record TaskWriterCoverageEntry(string Id, string Source, string Strategy, string Acceptance, string State);

/// <summary>Executable, conservative coverage registry. Test names are traceability, not runtime proof of a test pass.</summary>
public static class TaskWriterCoverage
{
    public static IReadOnlyList<TaskWriterCoverageEntry> Entries { get; } = Array.AsReadOnly(new[]
    {
        new TaskWriterCoverageEntry("task.create","src/TaskRite.Api.Infrastructure/Tasks/TaskCommandService.cs","Initial server version and same-transaction membership","new task plus initial sprint membership","ExemptCreation"),
        new("task.full","src/TaskRite.Api.Infrastructure/Tasks/TaskCommandService.cs","Task lock, actor and expected version in transaction","20 same-revision updates","Adopted"),
        new("task.delete","src/TaskRite.Api.Infrastructure/Tasks/TaskCommandService.cs","Delete-specific permission; tombstone, membership and history transaction","DELETE versus DELETE","Adopted"),
        new("task.column","src/TaskRite.Api.Infrastructure/Tasks/TaskFieldMutationService.cs","Global task CAS","simultaneous column status and assignee","Adopted"),
        new("task.column.delete","src/TaskRite.Api.Infrastructure/Tasks/TaskColumnMover.cs","Tasks locked and their versions read in the transaction that deletes the column","deleting a column moves its tasks","Adopted"),
        new("task.assignee","src/TaskRite.Api.Infrastructure/Tasks/TaskFieldMutationService.cs","Global task CAS and principal validation","simultaneous column status and assignee","Adopted"),
        new("task.planning","src/TaskRite.Api.Infrastructure/Tasks/TaskPlanningService.cs","Global task CAS; parent epic and dependency cycle validation in transaction","type, epic, acceptance criteria and estimates as one set","Adopted"),
        new("task.sprints","src/TaskRite.Api.Infrastructure/Tasks/TaskSprintAssignmentService.cs","Global CAS plus SprintRevision and membership guard","sprint membership changes invalidate","Adopted"),
        new("support.create","src/TaskRite.Api.Infrastructure/SupportTickets/SupportTicketTaskConversionRepository.cs","Single initial server-owned version; conversion transaction","SUPPORT real conversion under enforced CAS","ExemptCreation"),
        new("git.recovery.runner","src/TaskRite.Api.Infrastructure/Tasks/TaskBranchRecovery.cs","Authenticated scoped lease; lookup-only; no remote mutation","RECOVERY two-process claim and lease expiry","Partial"),
        new("git.recovery.link","src/TaskRite.Api.Infrastructure/Tasks/TaskBranchWorkflow.cs","Original actor, original task version, live mapping and current session; fenced lease","RECOVERY known remote success completes once","Partial"),
        new("git.recovery.review","src/TaskRite.Api.Infrastructure/Tasks/TaskBranchRecovery.cs","IntegrationManage plus actor/session, review rowversion, evidence hash","RECOVERY operator decision and terminal retention","Partial"),
        new("git.branch","src/TaskRite.Api.Infrastructure/Tasks/TaskBranchWorkflow.cs","Durable intent and one dispatch; pinned mapping and final CAS; unknown retained","GIT uncertain timeout preserves Unknown","Partial")
    });
    private static readonly string[] Required = { "task.create", "task.full", "task.delete", "task.column", "task.column.delete", "task.assignee", "task.planning", "task.sprints", "support.create", "git.branch", "git.recovery.runner", "git.recovery.link", "git.recovery.review" };
    public static bool IsWellFormed => Entries.Select(x => x.Id).Order().SequenceEqual(Required.Order())
        && Entries.All(x => !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Strategy) && !string.IsNullOrWhiteSpace(x.Acceptance));
    public static bool AllRequiredWritersAdopted => IsWellFormed && Entries.All(x => x.State is "Adopted" or "ExemptCreation");
}
