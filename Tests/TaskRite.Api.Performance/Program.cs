using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TaskRite.Api.Infrastructure.Tasks;

if (args is ["--revision-lookup"])
{
    RevisionLookupBenchmark.Run();
    return;
}
if (args.Length != 0)
    throw new ArgumentException("Unsupported benchmark mode.");

var results = new List<object>();
foreach (var taskCount in new[] { 100, 1_000, 10_000, 100_000 })
{
    var rows = Enumerable.Range(0, taskCount * 3).Select(i => new Row(i % taskCount, i, "synthetic")).ToArray();
    Func<Dictionary<int, List<View>>> before = () => rows.GroupBy(x => x.TaskId).ToDictionary(
        g => g.Key,
        g => g.Select(x => new View(x.Id, x.Name)).ToList());
    Func<Dictionary<int, List<View>>> after = () => TaskLookupProjection.Build(
        rows,
        static x => x.TaskId,
        static x => new View(x.Id, x.Name));
    if (JsonSerializer.Serialize(before()) != JsonSerializer.Serialize(after()))
        throw new InvalidOperationException("Projection changed");
    for (var i = 0; i < 20; i++)
    {
        GC.KeepAlive(before());
        GC.KeepAlive(after());
    }
    var payloadBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(before()));
    var measurements = new Dictionary<string, List<(double Ms, long Bytes)>> { ["before"] = [], ["after"] = [] };
    var iterations = taskCount >= 100_000 ? 1 : taskCount >= 10_000 ? 3 : 20;
    for (var round = 0; round < 30; round++)
    {
        foreach (var name in round % 2 == 0 ? new[] { "before", "after" } : new[] { "after", "before" })
        {
            var action = name == "before" ? before : after;
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++)
                GC.KeepAlive(action());
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
            measurements[name].Add((elapsed, (GC.GetAllocatedBytesForCurrentThread() - allocated) / iterations));
        }
    }
    var stats = measurements.ToDictionary(x => x.Key, x =>
    {
        var times = x.Value.Select(v => v.Ms).Order().ToArray();
        return new { meanMs = times.Average(), p50Ms = times[14], p95Ms = times[28], allocatedBytes = x.Value.Average(v => v.Bytes) };
    });
    results.Add(new { taskCount, rowCount = rows.Length, iterations, syntheticLookupJsonBytes = payloadBytes, stats });
}
Console.WriteLine(JsonSerializer.Serialize(
    new
    {
        runtime = Environment.Version.ToString(),
        scope = "Synthetic in-memory grouping/projection only; no API, database, host or workers",
        results
    },
    new JsonSerializerOptions { WriteIndented = true }));

sealed record Row(int TaskId, int Id, string Name);
sealed record View(int Id, string Name);
