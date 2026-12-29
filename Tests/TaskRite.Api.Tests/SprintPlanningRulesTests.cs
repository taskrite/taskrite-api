using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SprintPlanningRulesTests
{
    [Theory]
    [InlineData("planned", 2, 2, true)]
    [InlineData("active", 2, 2, true)]
    [InlineData("completed", 2, 2, false)]
    [InlineData("cancelled", 2, 2, false)]
    [InlineData("active", 3, 2, false)]
    public void ScheduleRejectsClosedSprintsAndStaleRevisions(string status, long current, long expected, bool allowed)
        => Assert.Equal(allowed, SprintPlanningRules.CanEditSchedule(status, current, expected));

    [Fact]
    public void TaskSetMustMatchEveryRevisionWithoutDuplicates()
    {
        SprintTaskRevision[] actual =
        [
            new() { TaskId = 1, SprintRevision = 4, Revision = "0x0000000000000001" },
            new() { TaskId = 2, SprintRevision = 1, Revision = "0x0000000000000002" }
        ];
        Assert.True(SprintPlanningRules.RevisionsMatch(actual.Reverse().ToArray(), actual, true));
        Assert.False(SprintPlanningRules.RevisionsMatch([actual[0]], actual, true));
        Assert.False(SprintPlanningRules.RevisionsMatch([actual[0], actual[0]], actual, true));
        Assert.False(SprintPlanningRules.RevisionsMatch([actual[0], new() { TaskId = 2, SprintRevision = 1, Revision = "stale" }], actual, true));
        Assert.True(SprintPlanningRules.RevisionsMatch([actual[0], new() { TaskId = 2, SprintRevision = 1 }], actual, false));
    }

    [Fact]
    public void TargetMustBeDifferentInSameProductPlannedAndFollowingSource()
    {
        var end = new DateTime(2026, 11, 8);
        Assert.True(SprintPlanningRules.IsTargetAvailable(1, 2, 8, 8, "planned", end, end.AddDays(1)));
        Assert.False(SprintPlanningRules.IsTargetAvailable(1, 1, 8, 8, "planned", end, null));
        Assert.False(SprintPlanningRules.IsTargetAvailable(1, 2, 8, 9, "planned", end, null));
        Assert.False(SprintPlanningRules.IsTargetAvailable(1, 2, 8, 8, "active", end, null));
        Assert.False(SprintPlanningRules.IsTargetAvailable(1, 2, 8, 8, "planned", end, end));
    }

    [Fact]
    public async Task InvalidAndUnauthenticatedRequestsDoNotOpenStorage()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "invalid-no-storage-allowed"
        }).Build();
        var service = new TaskSprintCommandService(configuration, NullLogger<TaskSprintCommandService>.Instance, null!);
        Assert.Equal(OperationErrorType.Unauthorized, (await service.UpdateScheduleAsync(1, new(), 0)).ErrorType);
        Assert.Equal(
            OperationErrorType.Validation,
            (await service.UpdateScheduleAsync(1, new() { StartDate = new(2026, 11, 9), EndDate = new(2026, 11, 8), ExpectedSprintRevision = 0 }, 1)).ErrorType);
        Assert.Equal(
            OperationErrorType.PreconditionRequired,
            (await service.UpdateScheduleAsync(1, new() { StartDate = new(2026, 11, 1), EndDate = new(2026, 11, 8) }, 1)).ErrorType);
        Assert.Equal(OperationErrorType.Unauthorized, (await service.CompleteSprintAsync(1, null, 0)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.CompleteSprintAsync(1, new() { UnfinishedDisposition = "delete" }, 1)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.CompleteSprintAsync(1, new() { UnfinishedDisposition = "sprint", TargetSprintId = 1 }, 1)).ErrorType);
        Assert.Equal(OperationErrorType.PreconditionRequired, (await service.CompleteSprintAsync(1, new() { UnfinishedDisposition = "backlog" }, 1)).ErrorType);
    }
}
