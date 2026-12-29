using System.Diagnostics;
using System.Text.Json;

internal static class RevisionLookupBenchmark
{
    internal static void Run()
    {
        var results = new List<object>();
        foreach (var size in new[] { 100, 1_000, 10_000 })
        {
            var expected = Enumerable.Range(1, size).Select(id => new Revision(id, $"revision-{id}")).Reverse().ToArray();
            var pending = Enumerable.Range(1, size).Where(id => id % 2 != 0).ToArray();
            Func<List<Revision>> before = () => pending.Select(id => expected.Single(revision => revision.TaskId == id)).ToList();
            Func<List<Revision>> after = () =>
            {
                Dictionary<int, Revision>? index = null;
                var result = new List<Revision>(pending.Length);
                foreach (var id in pending)
                {
                    index ??= expected.ToDictionary(revision => revision.TaskId);
                    result.Add(index[id]);
                }
                return result;
            };
            if (!before().SequenceEqual(after()))
                throw new InvalidOperationException("Revision mapping changed");
            for (var i = 0; i < 10; i++)
            {
                GC.KeepAlive(before());
                GC.KeepAlive(after());
            }
            var values = new Dictionary<string, List<(double Ms, long Bytes)>> { ["before"] = [], ["after"] = [] };
            var iterations = size == 10_000 ? 1 : 10;
            for (var round = 0; round < 30; round++)
                foreach (var name in round % 2 == 0 ? new[] { "before", "after" } : new[] { "after", "before" })
                {
                    var action = name == "before" ? before : after;
                    var allocated = GC.GetAllocatedBytesForCurrentThread();
                    var started = Stopwatch.GetTimestamp();
                    for (var i = 0; i < iterations; i++)
                        GC.KeepAlive(action());
                    values[name].Add((Stopwatch.GetElapsedTime(started).TotalMilliseconds / iterations,
                        (GC.GetAllocatedBytesForCurrentThread() - allocated) / iterations));
                }
            results.Add(new
            {
                tasks = size,
                pending = pending.Length,
                samples = 30,
                stats = values.ToDictionary(pair => pair.Key, pair =>
                {
                    var times = pair.Value.Select(x => x.Ms).Order().ToArray();
                    return new
                    {
                        meanMs = times.Average(),
                        p50Ms = times[14],
                        p95Ms = times[28],
                        allocatedBytes = pair.Value.Average(x => x.Bytes)
                    };
                })
            });
        }
        Console.WriteLine(JsonSerializer.Serialize(
            new { scope = "in-memory revision selection; no SQL, transaction or HTTP", results },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record Revision(int TaskId, string Token);
}
