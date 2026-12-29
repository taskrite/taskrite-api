using System.Text.Json;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Performance;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class PerformanceRegressionTests
{
    [Fact]
    public void PercentilesUseNearestRankAndDoNotMutateSamples()
    {
        var values = Enumerable.Range(1, 100).Select(x => (double)x).Reverse().ToArray();
        Assert.Equal(50, BenchmarkStatistics.Percentile(values, .5));
        Assert.Equal(95, BenchmarkStatistics.Percentile(values, .95));
        Assert.Equal(99, BenchmarkStatistics.Percentile(values, .99));
        Assert.Equal(100, values[0]);
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Percentile([], .5));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Percentile([double.NaN], .5));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchmarkStatistics.Percentile([1], 0));
    }

    [Fact]
    public void RevisionIndexPreservesObjectsAndMismatchDenial()
    {
        var revisions = Enumerable.Range(1, 1000).Select(id => new SprintTaskRevision { TaskId = id, SprintRevision = id, Revision = $"0x{id:X16}" }).Reverse().ToArray();
        var actual = revisions.OrderBy(row => row.TaskId).ToArray();
        Assert.True(SprintPlanningRules.RevisionsMatch(revisions, actual, true));
        var index = revisions.ToDictionary(revision => revision.TaskId);
        foreach (var task in actual.Where(task => task.TaskId % 2 != 0))
            Assert.Same(revisions.Single(row => row.TaskId == task.TaskId), index[task.TaskId]);
        Assert.False(SprintPlanningRules.RevisionsMatch(revisions[..^1], actual, true));
        Assert.False(SprintPlanningRules.RevisionsMatch([.. revisions[..^1], revisions[0]], actual, true));
        var changed = JsonSerializer.Deserialize<SprintTaskRevision[]>(JsonSerializer.Serialize(actual))!;
        changed[0].Revision = "stale";
        Assert.False(SprintPlanningRules.RevisionsMatch(revisions, changed, true));
    }

    [Fact]
    public void CompletionBuildsIndexOnlyAfterRevisionValidationAndKeepsSnapshotsAndTransaction()
    {
        var source = Read("src/TaskRite.Api.Infrastructure/Tasks/TaskSprintCommandService.Completion.cs");
        var completion = source.Split("public async Task<OperationResult> CompleteSprintAsync", StringSplitOptions.None)[1];
        Assert.True(completion.IndexOf("SprintPlanningRules.RevisionsMatch", StringComparison.Ordinal) < completion.IndexOf("expectedByTaskId", StringComparison.Ordinal));
        Assert.Contains("expectedByTaskId ??= request.ExpectedTaskRevisions!.ToDictionary", completion);
        Assert.Contains("var expected = expectedByTaskId[task.Id]", completion);
        Assert.Contains("TaskConcurrency.ArmAsync(_planningConfiguration, connection, tx, task.Id, userId, expected.Revision)", completion);
        Assert.DoesNotContain("ExpectedTaskRevisions!.Single", completion);
    }

    [Fact]
    public void BenchmarkCannotLoadProductionHostOrAcceptConnectionStrings()
    {
        var source = Read("Tests/TaskRite.Api.ApiPerformance/Program.cs");
        Assert.DoesNotContain("WebApplication.CreateBuilder", source);
        Assert.DoesNotContain("AddEnvironmentVariables", source);
        Assert.DoesNotContain("AddJsonFile", source);
        Assert.DoesNotContain("new HttpClient", source);
        Assert.Contains("AddInMemoryCollection(settings)", source);
        Assert.True(source.IndexOf("DockerTestEnvironment.Require();", StringComparison.Ordinal) < source.IndexOf("new SqlConnection", StringComparison.Ordinal));
        Assert.Contains("DockerTestEnvironment.VerifyActualAsync", source);
        Assert.Matches(@"if \(ownedSql\)\s+DockerTestEnvironment\.Require\(\);", source);
    }

    private static string Read(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, relative));
    }
}
