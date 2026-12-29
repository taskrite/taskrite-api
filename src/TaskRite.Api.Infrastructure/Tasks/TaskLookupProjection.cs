namespace TaskRite.Api.Infrastructure.Tasks;

// Request-local DTO preparation only. Callers supply rows already authorized by
// their SQL query. Never retains data or changes row/key encounter order.
internal static class TaskLookupProjection
{
    internal static Dictionary<int, List<TValue>> Build<TSource, TValue>(
        IEnumerable<TSource> rows,
        Func<TSource, int> taskId,
        Func<TSource, TValue> project)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(taskId);
        ArgumentNullException.ThrowIfNull(project);

        var lookup = new Dictionary<int, List<TValue>>();
        foreach (var row in rows)
        {
            var id = taskId(row);
            if (!lookup.TryGetValue(id, out var items))
            {
                items = [];
                lookup.Add(id, items);
            }
            items.Add(project(row));
        }
        return lookup;
    }
}
