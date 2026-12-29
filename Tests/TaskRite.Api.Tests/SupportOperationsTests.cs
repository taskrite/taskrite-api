using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Application.SupportOperations.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportOperationsTests
{
    [Theory]
    [InlineData("system_admin", false)]
    [InlineData("user", true)]
    public async Task NotificationHttpActionsDoNotAcceptAdministratorIdCollisions(string role, bool allowed)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "7"), new(ClaimTypes.Role, role)], "fixture"));
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var controller = new MessagesController(null!);
        var context = new ActionExecutingContext(action, [], new Dictionary<string, object?>(), controller);
        var called = false;
        await controller.OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult(new ActionExecutedContext(action, [], controller));
        });
        Assert.Equal(allowed, called);
        if (!allowed)
            Assert.IsType<ForbidResult>(context.Result);
    }

    [Theory]
    [InlineData(-11, null)]
    [InlineData(-10, "SLAWarning")]
    [InlineData(-1, "SLAWarning")]
    [InlineData(0, "SLABreached")]
    [InlineData(14, "SLABreached")]
    [InlineData(15, "SLAEscalated")]
    public void ConfiguredThresholdsAreHonored(int offset, string? expected)
    {
        var due = DateTimeOffset.Parse("2026-10-30T12:00:00Z");
        Assert.Equal(expected, SupportOperationsPolicy.Due(due.AddMinutes(offset), due, false, 10, 15));
    }

    [Fact]
    public void NoExampleWarningOrEscalationIsEnabledImplicitly()
    {
        var due = DateTimeOffset.UtcNow;
        Assert.Null(SupportOperationsPolicy.Due(due.AddMinutes(-1), due, false, null, null));
        Assert.Equal("SLABreached", SupportOperationsPolicy.Due(due.AddYears(1), due, false, null, null));
    }

    [Fact]
    public void CompletedTargetCannotEscalate()
    {
        var due = DateTimeOffset.UtcNow;
        Assert.Null(SupportOperationsPolicy.Due(due.AddDays(3), due, true, 10, 15));
    }

    [Fact]
    public void SupportOutboxCannotTargetAnotherCanonicalTicket()
    {
        var scope = new NotificationOutboxScope(1, 2, "support-ticket", 42, "CustomerReplied:7:user:9");
        var message = new CreateNotificationMessage
        {
            UserIds = [9],
            SupportTicketId = 43,
            Icon = "support-ticket",
            Title = "CustomerReplied",
            Content = "Update",
            ActionUrl = "/crm/support?ticketId=42"
        };
        Assert.Throws<NotificationOutboxUnavailableException>(() => NotificationOutboxContract.Canonical(message, scope));
    }

    [Fact]
    public void StableEventIdentityIsScopedAndReplayable()
    {
        var scope = new NotificationOutboxScope(1, 2, "support-ticket", 42, "SLABreached:Resolution:7:user:9");
        Assert.Equal(NotificationOutboxContract.EventId(scope), NotificationOutboxContract.EventId(scope));
        Assert.NotEqual(NotificationOutboxContract.EventId(scope), NotificationOutboxContract.EventId(scope with { AccountId = 2 }));
        Assert.NotEqual(NotificationOutboxContract.EventId(scope), NotificationOutboxContract.EventId(scope with { AggregateId = 43 }));
    }

    [Fact]
    public void NullSupportFieldDoesNotChangeLegacyWireHash()
    {
        var json = JsonSerializer.Serialize(new CreateNotificationMessage());
        Assert.DoesNotContain("SupportTicketId", json);
    }

    [Fact]
    public void PreferenceUpdateMustNameEveryEventOnce()
    {
        var complete = SupportOperationsPolicy.Events.Select(name => new SupportNotificationPreference(name, true)).ToArray();
        Assert.True(SupportOperationsPolicy.AreCompletePreferences(complete));
        Assert.False(SupportOperationsPolicy.AreCompletePreferences(complete[1..]));
        Assert.False(SupportOperationsPolicy.AreCompletePreferences([complete[0], .. complete[..^1]]));
        Assert.False(SupportOperationsPolicy.AreCompletePreferences([new("Unknown", true), .. complete[1..]]));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(1, 0, true)]
    [InlineData(525600, 525600, true)]
    [InlineData(0, null, false)]
    [InlineData(525601, null, false)]
    [InlineData(null, -1, false)]
    [InlineData(null, 525601, false)]
    public void EscalationPolicyMinutesAreBounded(int? warning, int? escalation, bool valid)
        => Assert.Equal(valid, SupportOperationsPolicy.IsValidEscalationPolicy(Policy(warning, escalation, [])));

    [Fact]
    public void EscalationPolicyRecipientsAreBounded()
    {
        Assert.True(SupportOperationsPolicy.IsValidEscalationPolicy(Policy(null, null, Enumerable.Range(1, 100).ToArray())));
        Assert.False(SupportOperationsPolicy.IsValidEscalationPolicy(Policy(null, null, Enumerable.Range(1, 101).ToArray())));
        Assert.False(SupportOperationsPolicy.IsValidEscalationPolicy(Policy(null, null, [0])));
    }

    private static SupportEscalationPolicy Policy(int? warning, int? escalation, int[] recipients)
        => new(true, warning, escalation, true, recipients, true, 0);
}
