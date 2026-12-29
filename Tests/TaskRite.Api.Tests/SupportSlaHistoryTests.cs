using System.Text.Json;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Serialization;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportSlaHistoryTests
{
    private static readonly DateTime Created = new(2026, 11, 1, 10, 0, 0);

    private static readonly Dictionary<string, SupportTicketSlaPolicy> Policies = new()
    { ["medium"] = new() { FirstResponseMinutes = 60, ResolutionMinutes = 240 } };

    [Theory]
    [InlineData("closed", false)]
    [InlineData("resolved", false)]
    [InlineData("completed", false)]
    [InlineData("closed", true)]
    [InlineData("resolved", true)]
    [InlineData("completed", true)]
    public void Unverifiable_terminal_outcomes_do_not_change_with_clock(string status, bool invalid)
    {
        DateTime? completion = invalid ? Created.AddMinutes(-1) : null;
        foreach (var now in new[] { Created.AddMinutes(30), Created.AddDays(90) })
        {
            var sla = TicketSlaCalculator.Calculate(Created, completion, status, "medium", null, Policies, now);
            Assert.Equal("unknown", sla.status);
            Assert.False(sla.isVerifiable);
            Assert.False(sla.isActiveRisk);
            Assert.False(sla.isHistoricalBreach);
            Assert.False(sla.firstResponseBreached);
            Assert.False(sla.resolutionBreached);
            Assert.Equal("unknown", sla.firstResponseOutcome);
            Assert.Equal("unknown", sla.resolutionOutcome);
            Assert.Null(sla.firstResponseOverdueMinutes);
            Assert.Null(sla.resolutionOverdueMinutes);
            Assert.Equal(0, sla.elapsedMinutes);
            Assert.Equal(0, sla.progressPercent);
        }
    }

    [Theory]
    [InlineData(60, "met", false, 0)]
    [InlineData(61, "breached", true, 1)]
    public void Proven_first_response_survives_unknown_resolution(int minutes, string outcome, bool breach, int overdue)
    {
        var sla = TicketSlaCalculator.Calculate(Created, null, "closed", "medium", Created.AddMinutes(minutes), Policies, Created.AddDays(40));
        Assert.Equal("unknown", sla.status);
        Assert.Equal(outcome, sla.firstResponseOutcome);
        Assert.Equal(breach, sla.firstResponseBreached);
        Assert.Equal(breach, sla.isHistoricalBreach);
        Assert.Equal(overdue, sla.firstResponseOverdueMinutes);
        Assert.Null(sla.resolutionOverdueMinutes);
    }

    [Fact]
    public void Reopen_keeps_active_original_deadlines_and_v1_boolean_wire_types()
    {
        var active = TicketSlaCalculator.Calculate(Created, Created.AddHours(1), "reopened", "medium", Created.AddMinutes(30), Policies, Created.AddHours(8));
        Assert.True(active.isActiveRisk);
        Assert.False(active.isHistoricalBreach);
        Assert.Equal("breached", active.resolutionOutcome);
        var unknown = TicketSlaCalculator.Calculate(Created, null, "closed", "medium", null, Policies, Created.AddDays(2));
        var json = JsonSerializer.SerializeToElement(unknown);
        Assert.Equal(JsonValueKind.False, json.GetProperty("resolutionBreached").ValueKind);
        Assert.Equal(2, json.GetProperty("contractVersion").GetInt32());
        Assert.Equal("unknown", json.GetProperty("status").GetString());
    }

    [Fact]
    public void Valid_first_completion_keeps_frozen_terminal_result()
    {
        foreach (var now in new[] { Created.AddHours(6), Created.AddDays(365) })
        {
            var sla = TicketSlaCalculator.Calculate(Created, Created.AddHours(4), "closed", "medium", Created.AddMinutes(60), Policies, now);
            Assert.Equal("met", sla.status);
            Assert.True(sla.isVerifiable);
            Assert.Equal("met", sla.resolutionOutcome);
            Assert.Equal(0, sla.resolutionOverdueMinutes);
        }
    }

    [Fact]
    public void Missing_department_dates_serialize_as_null_without_inventing_dates_or_changing_timezone()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        BusinessTimestampJson.Configure(options);
        var dto = new DepartmentDto();
        var empty = JsonSerializer.SerializeToElement(dto, options);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("createdAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("updatedAt").ValueKind);
        dto.createdAt = Created;
        Assert.EndsWith("+03:00", JsonSerializer.SerializeToElement(dto, options).GetProperty("createdAt").GetString());
    }
}
