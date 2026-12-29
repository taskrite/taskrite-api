namespace TaskRite.Api.Application.Tasks;

/// <summary>"Relates to" links are symmetric, so each pair of tasks is stored once.</summary>
public static class TaskRelationRules
{
    /// <summary>Why the two tasks cannot be linked, or null when the pair is acceptable.</summary>
    public static string? ValidatePair(int taskId, int relatedTaskId)
    {
        if (relatedTaskId <= 0)
            return "Select a related task.";
        return relatedTaskId == taskId ? "A task cannot be related to itself." : null;
    }

    /// <summary>The stored order of a pair: smaller id first.</summary>
    public static (int Low, int High) OrderPair(int taskId, int relatedTaskId) =>
        taskId < relatedTaskId ? (taskId, relatedTaskId) : (relatedTaskId, taskId);
}
