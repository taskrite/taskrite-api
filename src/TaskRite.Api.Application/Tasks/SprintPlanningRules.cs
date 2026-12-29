using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public static class SprintPlanningRules
{
    public static bool RevisionsMatch(IReadOnlyCollection<SprintTaskRevision>? expected, IReadOnlyCollection<SprintTaskRevision> actual, bool enforceTaskRevision)
    {
        if (expected is null || expected.Count != actual.Count)
            return false;
        var map = new Dictionary<int, SprintTaskRevision>();
        foreach (var revision in expected)
            if (!map.TryAdd(revision.TaskId, revision))
                return false;
        return actual.All(task => map.TryGetValue(task.TaskId, out var revision) && task.SprintRevision == revision.SprintRevision && (!enforceTaskRevision || string.Equals(task.Revision, revision.Revision, StringComparison.OrdinalIgnoreCase)));
    }

    public static bool CanEditSchedule(string status, long currentRevision, long expectedRevision) =>
        status is "active" or "planned" && expectedRevision >= 0 && currentRevision == expectedRevision;

    public static bool IsTargetAvailable(int sourceId, int targetId, int sourceProductId, int targetProductId, string status, DateTime? sourceEnd, DateTime? targetStart) =>
        sourceId != targetId && sourceProductId == targetProductId && status == "planned" && (sourceEnd is null || targetStart is null || targetStart > sourceEnd);
}
