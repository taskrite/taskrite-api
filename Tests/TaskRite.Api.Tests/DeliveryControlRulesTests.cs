using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.DeliveryControl;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DeliveryControlRulesTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public void SupportedWindows(int days) => new DeliveryControlRequest { DueWindowDays = days }.Validate();

    [Theory]
    [InlineData("invalid", "all", "all")]
    [InlineData("all", "invalid", "all")]
    [InlineData("all", "all", "invalid")]
    public void InvalidFilters(string work, string signal, string view)
        => Assert.Throws<ArgumentException>(() => new DeliveryControlRequest { WorkType = work, Signal = signal, QuickView = view }.Validate());

    [Fact]
    public void InvalidBoundaries()
    {
        Assert.Throws<ArgumentException>(() => new DeliveryControlRequest { Page = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new DeliveryControlRequest { PageSize = 51 }.Validate());
        Assert.Throws<ArgumentException>(() => new DeliveryControlRequest { DepartmentId = 0 }.Validate());
    }

    [Fact]
    public void UnsupportedDecisionIsExplicit() => Assert.Throws<NotSupportedException>(() => new DeliveryControlRequest { QuickView = "decision" }.Validate());

    [Fact]
    public void MetricsCountBothTypes() => Assert.Equal(5, new DeliveryMetric { Tasks = 2, Tickets = 3 }.Total);

    [Theory]
    [InlineData("Task", "/crm/dashboard?taskId=5&taskDrawer=1")]
    [InlineData("Ticket", "/crm/dashboard?ticketId=5&ticketDrawer=1&productId=10")]
    public void NotificationLinkOpensTheWorkItem(string workType, string expected) => Assert.Equal(expected, DeliveryFollowupAccess.ActionUrl(10, workType, 5));

    private static DeliveryFollowup Row()
        => new() { Id = 1, ProductId = 10, WorkType = "Task", WorkId = 5, RequestedByUserId = 7, RequestedToUserId = 8, RequestedAt = DateTimeOffset.UtcNow.AddHours(-2) };

    [Fact]
    public void OnlyRecipientCanAnswer()
    {
        DeliveryFollowupRules.Authorize(Row(), 8, "answer");
        Assert.Equal(404, Assert.Throws<DeliveryFollowupException>(() => DeliveryFollowupRules.Authorize(Row(), 9, "answer")).StatusCode);
    }

    [Fact]
    public void OnlyRequesterCanRemindOrCancel()
    {
        foreach (var action in new[] { "remind", "cancel" })
        {
            DeliveryFollowupRules.Authorize(Row(), 7, action);
            Assert.Throws<DeliveryFollowupException>(() => DeliveryFollowupRules.Authorize(Row(), 8, action));
        }
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("cancelled")]
    public void TerminalRequestsCannotTransition(string status)
    {
        var row = Row();
        row.Status = status;
        Assert.Equal(409, Assert.Throws<DeliveryFollowupException>(() => DeliveryFollowupRules.RequirePending(row)).StatusCode);
    }

    [Fact]
    public void ReminderHasHourlyCooldownAndDailyLimit()
    {
        var now = DateTimeOffset.UtcNow;
        var row = Row();
        DeliveryFollowupRules.RequireReminder(row, now, 2);
        row.LastReminderAt = now.AddMinutes(-59);
        Assert.Equal(429, Assert.Throws<DeliveryFollowupException>(() => DeliveryFollowupRules.RequireReminder(row, now, 0)).StatusCode);
        row.LastReminderAt = now.AddHours(-2);
        Assert.Throws<DeliveryFollowupException>(() => DeliveryFollowupRules.RequireReminder(row, now, 3));
    }

    [Fact]
    public async Task DisabledFeatureFailsBeforeOpeningDatabase()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var service = new DeliveryFollowupService(config, new Actor());
        var ex = await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.CreateAsync(10, new() { WorkType = "Task", WorkId = 1, OperationId = Guid.NewGuid() }, default));
        Assert.Equal(503, ex.StatusCode);
    }

    [Fact]
    public async Task InvalidRequestCannotOpenConnection()
    {
        var service = new DeliveryFollowupService(new ConfigurationBuilder().Build(), new Actor());
        Assert.Equal(400, (await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.CreateAsync(10, new() { WorkType = "Task", WorkId = -1 }, default))).StatusCode);
    }

    [Fact]
    public async Task ListIsEmptyWhenNotificationQueueIsOff()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DeliveryControl:FollowUps:Enabled"] = "true" }).Build();
        var service = new DeliveryFollowupService(config, new Actor());
        Assert.Empty(await service.ListAsync(10, "Task", 1, default));
    }

    [Fact]
    public async Task ListIsEmptyWhenFeatureIsOff()
    {
        var service = new DeliveryFollowupService(new ConfigurationBuilder().Build(), new Actor());
        Assert.Empty(await service.ListAsync(10, "Task", 1, default));
    }

    [Fact]
    public async Task ListIsEmptyWhenQueueFlagIsMalformed()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DeliveryControl:FollowUps:Enabled"] = "true", [NotificationOutboxContract.ProducerFlag] = "maybe" })
            .Build();
        Assert.Empty(await new DeliveryFollowupService(config, new Actor()).ListAsync(10, "Task", 1, default));
    }

    [Fact]
    public async Task ListStillRejectsInvalidWorkWhenQueueIsOff()
    {
        var service = new DeliveryFollowupService(new ConfigurationBuilder().Build(), new Actor());
        Assert.Equal(400, (await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.ListAsync(10, "Epic", 1, default))).StatusCode);
    }

    [Fact]
    public async Task UnauthenticatedCannotListAnyProduct()
    {
        var service = new DeliveryFollowupService(new ConfigurationBuilder().Build(), new Actor(false));
        Assert.Equal(401, (await Assert.ThrowsAsync<DeliveryFollowupException>(() => service.ListAsync(999, "Task", 1, default))).StatusCode);
    }

    private sealed class Actor(bool authenticated = true) : ICurrentUserService
    {
        public int UserId => 7;
        public bool IsAuthenticated => authenticated;
    }
}
