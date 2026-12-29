using System.Reflection;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.TimeEntries.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public class RemediationProxy : DispatchProxy
{
    public Func<string, object?[], object?> Handler { get; set; } = (_, _) => throw new InvalidOperationException("Unexpected call");
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!.Name, args ?? []);

    public static T Stub<T>(Func<string, object?[], object?> handler) where T : class
    {
        var value = Create<T, RemediationProxy>();
        ((RemediationProxy)(object)value).Handler = handler;
        return value;
    }
}

public sealed class P0AuthorizationAndTimeTests
{
    [Theory]
    [InlineData(-1, "task", "development", "09:00", "10:00")]
    [InlineData(25, "task", "development", "09:00", "10:00")]
    [InlineData(1, " ", "development", "09:00", "10:00")]
    [InlineData(1, "task", "", "09:00", "10:00")]
    [InlineData(1, "task", "development", "10:00", "09:00")]
    [InlineData(1, "task", "development", "23:00", "01:00")]
    [InlineData(1, "task", "development", "09:00", null)]
    [InlineData(1, "task", "development", "24:00", "25:00")]
    public async Task Create_and_update_reject_same_invalid_time_values(double hours, string task, string category, string? start, string? end)
    {
        var service = TimeService(10, out _);
        var create = await service.CreateTimeEntryAsync(new()
        {
            ProductId = 10,
            Task = task,
            Category = category,
            Hours = hours,
            Date = "2026-10-17",
            StartTime = start,
            EndTime = end
        });
        var update = await service.UpdateTimeEntryAsync(1, new() { Task = task, Category = category, Hours = hours, Date = "2026-10-17", StartTime = start, EndTime = end });
        Assert.False(create.Succeeded);
        Assert.False(update.Succeeded);
        Assert.Equal(create.Message, update.Message);
    }

    [Fact]
    public async Task Foreign_task_is_rejected_for_create_and_update_before_persistence()
    {
        var service = TimeService(20, out var writes);
        Assert.False((await service.CreateTimeEntryAsync(new() { ProductId = 10, TaskId = 99, Task = "work", Category = "dev", Hours = 1, Date = "2026-10-17" })).Succeeded);
        Assert.False((await service.UpdateTimeEntryAsync(1, new() { TaskId = 99, Task = "work", Category = "dev", Hours = 1, Date = "2026-10-17" })).Succeeded);
        Assert.Empty(writes);
    }

    [Fact]
    public async Task Same_product_task_and_manual_duration_are_persisted_without_invented_times()
    {
        var service = TimeService(10, out var writes);
        Assert.True((await service.CreateTimeEntryAsync(new() { ProductId = 10, TaskId = 99, Task = "work", Category = "dev", Hours = 2, Date = "2026-10-17" })).Succeeded);
        Assert.True((await service.UpdateTimeEntryAsync(1, new() { TaskId = 99, Task = "work", Category = "dev", Hours = 2, Date = "2026-10-17" })).Succeeded);
        Assert.Null(((TimeEntryCreateData)writes[0]).StartTime);
        Assert.Null(((TimeEntryUpdateData)writes[1]).EndTime);
    }

    private static TimeEntryService TimeService(int taskProductId, out List<object> writes)
    {
        var recorded = new List<object>();
        writes = recorded;
        var current = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_UserId" ? 5 : true);
        var repo = RemediationProxy.Stub<ITimeEntryRepository>((name, args) => name switch
        {
            "HasProductAccessAsync" => Task.FromResult(true),
            "GetOwnershipAsync" => Task.FromResult(new TimeEntryOwnership(10, 5, 5, true)),
            "GetDeveloperFullNameAsync" => Task.FromResult("Test User"),
            "CreateTimeEntryAsync" => RecordCreate(args),
            "UpdateTimeEntryAsync" => RecordUpdate(args),
            _ => throw new InvalidOperationException(name)
        });
        Task<int> RecordCreate(object?[] args)
        {
            recorded.Add(args[0]!);
            return Task.FromResult(1);
        }
        Task<bool> RecordUpdate(object?[] args)
        {
            recorded.Add(args[1]!);
            return Task.FromResult(true);
        }
        var workItems = RemediationProxy.Stub<IWorkItemAccessService>((name, _) => name switch
        {
            "GetTaskProductIdAsync" => Task.FromResult<int?>(taskProductId),
            "CanAccessTaskAsync" => Task.FromResult(true),
            _ => throw new InvalidOperationException(name)
        });
        return new TimeEntryService(current, repo, workItems);
    }
}
