using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Serialization;
using TaskRite.Api.Infrastructure.Tasks;
using TaskRite.Performance;
using TaskRite.TestIsolation;

try
{
    var include25 = args.LastOrDefault() == "--include-25";
    var options = include25 ? args[..^1] : args;
    var synthetic = options is ["synthetic"];
    var ownedSql = options is ["owned-sql", _, _, _];
    if (!synthetic && !ownedSql)
        throw new InvalidOperationException("BLOCKED_SAFETY:EXPLICIT_BENCHMARK_MODE_REQUIRED");
    if (include25 && (Environment.ProcessorCount < 4 || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 1_073_741_824))
        throw new InvalidOperationException("BLOCKED_ENVIRONMENT:INSUFFICIENT_RESOURCES_FOR_25");
    var productId = 11;
    var userId = 22;
    int[] sizes = [100, 1_000, 10_000];
    var settings = new Dictionary<string, string?> { ["Observability:Metrics:Enabled"] = "true", ["Observability:Sql:Enabled"] = "true" };
    if (ownedSql)
    {
        // Before parsing fixture IDs, constructing a SQL service, or touching SQL.
        // No dotenv, appsettings, arbitrary URL or connection string is accepted.
        DockerTestEnvironment.Require();
        if (!int.TryParse(options[1], out productId) || productId <= 0 || !int.TryParse(options[2], out userId) || userId <= 0
            || !int.TryParse(options[3], out var count) || count is < 1 or > 10_000)
            throw new InvalidOperationException("BLOCKED_SAFETY:BOUNDED_FIXTURE_REQUIRED");
        sizes = [count];
        settings["ConnectionStrings:Default"] = DockerTestEnvironment.RootConnection;
        await using var verification = new SqlConnection(settings["ConnectionStrings:Default"]);
        await verification.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(verification);
    }
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    BusinessTimestampJson.Configure(json);
    var cases = new List<object>();
    foreach (var size in sizes)
    {
        ITaskListQueryService query = synthetic
            ? new SyntheticSummary(size, productId)
            : new TaskListQueryService(configuration, NullLogger<TaskListQueryService>.Instance);
        var metrics = new TaskRiteMetrics();
        using var observer = new SqlPerformanceObserver(metrics, configuration);
        await observer.StartAsync(default);
        var pages = (int)Math.Ceiling(size / 250d);
        async Task<Sample> Request(int index)
        {
            if (ownedSql)
                DockerTestEnvironment.Require();
            using var activity = new Activity("owned-benchmark-request").Start();
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Path = "/api/Tasks/summary";
            context.SetEndpoint(new RouteEndpoint(
                _ => Task.CompletedTask,
                RoutePatternFactory.Parse("api/Tasks/summary"),
                0,
                EndpointMetadataCollection.Empty,
                "summary"));
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
                "synthetic-fixture-identity"));
            await using var body = new MemoryStream();
            context.Response.Body = body;
            var page = index % pages + 1;
            var middleware = new TaskRiteMetricsMiddleware(async http =>
            {
                var controller = new TasksController(
                    null!,
                    null!,
                    null!,
                    null!,
                    null!,
                    null!,
                    null!,
                    null!,
                    query,
                    null!,
                    null!,
                    null!,
                    null!,
                    null!)
                { ControllerContext = new ControllerContext { HttpContext = http } };
                var result = await controller.GetSummary(productId, false, null, page, 250, http.RequestAborted);
                if (result is not ObjectResult value || value.Value is not TaskPagedResult<TaskSummaryDto> data)
                    throw new InvalidOperationException("BENCHMARK_UNEXPECTED_CONTROLLER_RESULT");
                if (data.TotalCount != size
                    || data.Page != page
                    || data.Items.Count > 250
                    || data.Items.Any(task => task.ProductId != productId))
                    throw new InvalidOperationException("BENCHMARK_FIXTURE_SCOPE_OR_PAGINATION_MISMATCH");
                http.Response.StatusCode = value.StatusCode ?? 200;
                if (http.Response.StatusCode != 200)
                    throw new InvalidOperationException("BENCHMARK_NON_SUCCESS_RESPONSE");
                await http.Response.WriteAsJsonAsync(data, json, http.RequestAborted);
            }, configuration);
            var started = Stopwatch.GetTimestamp();
            await middleware.InvokeAsync(context, metrics, observer);
            return new Sample(Stopwatch.GetElapsedTime(started).TotalMilliseconds, body.Length, context.Response.StatusCode,
                (long?)activity.GetTagItem("taskrite.sql.command.count") ?? 0,
                (double?)activity.GetTagItem("taskrite.sql.command.duration_ms") ?? 0);
        }
        var first = await Request(0);
        for (var warm = 0; warm < 5; warm++)
            await Request(warm % pages);
        foreach (var concurrency in include25 ? new[] { 1, 5, 10, 25 } : new[] { 1, 5, 10 })
        {
            const int requests = 100;
            var samples = new Sample[requests];
            var active = 0;
            var peak = 0;
            var gc = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var allocated = GC.GetTotalAllocatedBytes(true);
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var elapsed = Stopwatch.StartNew();
            await Parallel.ForEachAsync(
                Enumerable.Range(0, requests),
                new ParallelOptions { MaxDegreeOfParallelism = concurrency },
                async (index, _) =>
                {
                    var current = Interlocked.Increment(ref active);
                    int observed;
                    do
                    {
                        observed = Volatile.Read(ref peak);
                    }
                    while (current > observed && Interlocked.CompareExchange(ref peak, current, observed) != observed);
                    try
                    {
                        samples[index] = await Request(index);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref active);
                    }
                });
            elapsed.Stop();
            process.Refresh();
            var durations = samples.Select(sample => sample.Milliseconds).ToArray();
            cases.Add(new
            {
                fixtureTasks = size,
                concurrency,
                peakObservedConcurrency = peak,
                requests,
                firstInvocation = first,
                meanMs = durations.Average(),
                p50Ms = BenchmarkStatistics.Percentile(durations, .5),
                p95Ms = BenchmarkStatistics.Percentile(durations, .95),
                p99Ms = BenchmarkStatistics.Percentile(durations, .99),
                meanResponseBytes = samples.Average(sample => sample.Bytes),
                errors = samples.Count(sample => sample.Status >= 400),
                sqlCommandsPerRequest = samples.Average(sample => sample.SqlCommands),
                sqlMillisecondsPerRequest = samples.Average(sample => sample.SqlMilliseconds),
                batchWallMs = elapsed.Elapsed.TotalMilliseconds,
                batchAllocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated,
                batchCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                workingSetBytes = process.WorkingSet64,
                gcCollections = Enumerable.Range(0, 3).Select(generation => GC.CollectionCount(generation) - gc[generation]).ToArray()
            });
        }
        var telemetry = metrics.RenderPrometheusText(false);
        if (!telemetry.Contains("taskrite_http_endpoint_duration_ms")
            || telemetry.Contains("ConnectionStrings")
            || telemetry.Contains("synthetic-fixture-identity"))
            throw new InvalidOperationException("BENCHMARK_TELEMETRY_CONTRACT_FAILED");
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        mode = synthetic ? "synthetic-controller-serialization" : "owned-sql-controller-serialization",
        scope = "Direct controller + response serialization + existing metrics; not full HTTP routing/JWT/session pipeline, not network latency",
        sqlMeasured = ownedSql,
        positiveCasesOnly = true,
        failurePolicy = "abort nonzero on any failed request",
        firstInvocationIsNotServerColdStart = true,
        runtime = Environment.Version.ToString(),
        cases
    }, new JsonSerializerOptions { WriteIndented = true }));
}
catch (Exception error)
{
    Console.Error.WriteLine(error is InvalidOperationException && error.Message.StartsWith("BLOCKED_", StringComparison.Ordinal)
        ? error.Message : $"BENCHMARK_FAILED:{error.GetType().Name}");
    Environment.ExitCode = 1;
}

internal sealed record Sample(double Milliseconds, long Bytes, int Status, long SqlCommands, double SqlMilliseconds);

internal sealed class SyntheticSummary : ITaskListQueryService
{
    private readonly TaskSummaryDto[] tasks;

    public SyntheticSummary(int count, int product) => tasks = Enumerable.Range(1, count).Select(id => new TaskSummaryDto
    {
        Id = id,
        ProductId = product,
        Title = $"Synthetic task {id}",
        DescriptionPreview = new string('x', 120),
        Priority = "medium",
        CreatedAt = new DateTime(2026, 11, 9),
        SprintRevision = 1,
        Revision = "0x0000000000000001",
        StoryPoints = 3,
    }).ToArray();

    public Task<OperationResult<TaskPagedResult<TaskSummaryDto>>> GetSummaryAsync(
        int productId,
        bool currentSprintOnly,
        int? sprintId,
        int page,
        int pageSize,
        int userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(OperationResult<TaskPagedResult<TaskSummaryDto>>.Success(new()
        {
            Items = tasks.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = tasks.Length,
            TotalPages = (int)Math.Ceiling(tasks.Length / (double)pageSize),
        }));
    }

    public Task<OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>> GetTasksAsync(
        int productId,
        bool currentSprintOnly,
        int userId)
        => throw new NotSupportedException();

    public Task<OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>> GetTasksBySprintAsync(
        int sprintId,
        int productId,
        int page,
        int pageSize,
        int userId)
        => throw new NotSupportedException();
}
