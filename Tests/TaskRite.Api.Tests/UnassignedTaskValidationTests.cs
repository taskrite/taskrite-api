using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class UnassignedTaskValidationTests
{
    private static TaskFieldMutationService Fields() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=127.0.0.1,1;Database=unused;Connect Timeout=1"
        }).Build(), null!, NullLogger<TaskFieldMutationService>.Instance);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Clearing_assignee_is_valid_but_requires_authentication(string? assignee)
    {
        var result = await Fields().UpdateAssigneeAsync(1, 0, new UpdateTaskAssigneeRequest { Assignee = assignee });
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
    }

    [Fact]
    public async Task Missing_request_and_invalid_assignment_still_fail_validation()
    {
        var service = Fields();
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateAssigneeAsync(1, 0, null)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateAssigneeAsync(1, 0, new() { Assignee = "Name without identity" })).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateAssigneeAsync(1, 0, new() { AssigneeId = 0 })).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateAssigneeAsync(1, 0, new() { AssigneePrincipalId = -1 })).ErrorType);
    }

    private static TaskCommandService Service() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=127.0.0.1,1;Database=unused;Connect Timeout=1"
        }).Build(), null!, NullLogger<TaskCommandService>.Instance);

    // userId=0 returns before a connection is constructed/opened. No SQL is issued.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Unassigned_create_passes_field_validation_and_still_requires_authentication(string assignee)
    {
        var result = await Service().CreateTaskAsync(new CreateTaskRequest
        { Title = "Unassigned task", ProductColumnId = 1, Assignee = assignee }, 0);
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Unassigned_update_passes_field_validation_and_still_requires_authentication(string assignee)
    {
        var result = await Service().UpdateTaskAsync(1, new UpdateTaskRequest
        { Title = "Unassigned task", ProductColumnId = 1, Assignee = assignee }, 0);
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
    }

    [Fact]
    public async Task Title_and_column_remain_required_for_unassigned_tasks()
    {
        var service = Service();
        Assert.Equal(OperationErrorType.Validation, (await service.CreateTaskAsync(new CreateTaskRequest { ProductColumnId = 1 }, 0)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.CreateTaskAsync(new CreateTaskRequest { Title = "Task" }, 0)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateTaskAsync(1, new UpdateTaskRequest { ProductColumnId = 1 }, 0)).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await service.UpdateTaskAsync(1, new UpdateTaskRequest { Title = "Task" }, 0)).ErrorType);
    }
}
