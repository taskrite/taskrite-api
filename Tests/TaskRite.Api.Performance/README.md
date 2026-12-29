# Task lookup projection microbenchmark

This executable links the exact internal production `TaskLookupProjection.cs` source.
It has no package/project references, API host, connection string, SQL client, workers,
HTTP client, migration or persistent cache. Synthetic input is created in memory.

From the backend root:

```powershell
dotnet run --project Tests/TaskRite.Api.Performance/TaskRite.Api.Performance.csproj -c Release -p:UseAppHost=false
```

The baseline is the former `GroupBy(...).ToDictionary(...Select(...).ToList())`
projection. Both implementations receive the same shuffled-by-key row sequence,
three related rows per task, at 100/1,000/10,000/100,000 task sizes. Serialized
synthetic lookup equality is checked outside the timed interval. The JSON byte
count describes that synthetic lookup, not an HTTP API response.

After 20 warm-up pairs, 30 rounds alternate before/after execution order. Each
sample averages 20 operations for small inputs, 3 for 10,000 tasks, and 1 for
100,000 tasks. JSON reports mean/p50/p95 of those batch-average samples, plus
same-thread allocated bytes per operation. Timing uses Stopwatch; allocation uses
GC.GetAllocatedBytesForCurrentThread. Input creation/serialization are excluded.

Run on the same idle machine in Release. Runtime/JIT, GC, machine load and input
distribution affect elapsed times; this small harness is not BenchmarkDotNet or
an endpoint load test. No API p95/p99, SQL latency, process CPU attribution, peak
working set or concurrency guarantee can be inferred. Re-run with production-like
synthetic distributions before relying on the allocation/time improvement for capacity.

## Revision-selection comparison

```powershell
dotnet run --project Tests/TaskRite.Api.Performance/TaskRite.Api.Performance.csproj -c Release -p:UseAppHost=false -- --revision-lookup
```

This compares the former per-task `Single` search against the completion path's
lazy per-request dictionary pattern, including index construction. It uses
100/1,000/10,000 expected revisions, reversed input order, and half unfinished
tasks. Both select identical revision objects. Ten warmup pairs and thirty
alternating rounds are used. Allocation can increase for some input sizes;
the comparison is a CPU/temporary-memory tradeoff, not a SQL/transaction latency
measurement. No database is opened.
