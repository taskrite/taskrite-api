using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.SupportOperations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportTicketRulesTests
{
    private static readonly DateTime Created = new(2026, 11, 5, 10, 0, 0, DateTimeKind.Unspecified);

    private static readonly Dictionary<string, SupportTicketSlaPolicy> Policies = new()
    {
        ["medium"] = new() { FirstResponseMinutes = 60, ResolutionMinutes = 240 },
        ["high"] = new() { FirstResponseMinutes = 60, ResolutionMinutes = 240 }
    };

    [Theory]
    [InlineData("a", true)]
    [InlineData("!~,", true)]
    [InlineData("", false)]
    [InlineData("with space", false)]
    [InlineData("tab\t", false)]
    [InlineData("ş", false)]
    public void Idempotency_key_accepts_only_printable_ascii_without_spaces(string key, bool valid)
        => Assert.Equal(valid, SupportTicketWritePolicy.IsValidIdempotencyKey(key));

    [Fact]
    public void Idempotency_key_is_limited_to_128_characters()
    {
        Assert.True(SupportTicketWritePolicy.IsValidIdempotencyKey(new string('k', 128)));
        Assert.False(SupportTicketWritePolicy.IsValidIdempotencyKey(new string('k', 129)));
    }

    [Fact]
    public void Update_changes_ignore_omitted_fields_and_letter_case()
    {
        var state = new SupportTicketUpdateState { OldStatus = "Open", OldPriority = "medium", OldAssigned = 4 };

        var echoed = SupportTicketUpdateChanges.Between(new() { Status = "open", AssignedTo = 4 }, state);
        Assert.Equal(new SupportTicketUpdateChanges(false, false, false), echoed);

        var changed = SupportTicketUpdateChanges.Between(new() { Status = "closed", Priority = "high", AssignedTo = null }, state);
        Assert.Equal(new SupportTicketUpdateChanges(true, true, true), changed);
    }

    [Fact]
    public void Update_body_tells_an_explicit_null_assignee_from_an_omitted_one()
    {
        Assert.False(new UpdateTicketDto { Status = "open" }.AssignedToSpecified);
        Assert.True(new UpdateTicketDto { AssignedTo = null }.AssignedToSpecified);
    }

    [Fact]
    public void Created_email_encodes_user_text_and_falls_back_for_missing_names()
    {
        var email = SupportTicketCreatedEmail.Compose(
            42, new CreateSupportTicketRequest { Title = "<b>x</b>", Description = " ", Priority = "high" }, null, "R&D", null);

        Assert.Equal("TaskRite | New support ticket SUP-42", email.Subject);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", email.Body);
        Assert.DoesNotContain("<b>x</b>", email.Body);
        Assert.Contains("R&amp;D", email.Body);
        Assert.Contains("Unknown department", email.Body);
        Assert.Contains("No description was entered.", email.Body);
    }

    [Theory]
    [InlineData("medium", 10, null, "on-track", "low", "within_sla")]
    [InlineData("medium", 45, null, "at-risk", "medium", "first_response_due_soon")]
    [InlineData("high", 45, null, "at-risk", "high", "first_response_due_soon")]
    [InlineData("medium", 45, 30, "on-track", "low", "within_sla")]
    [InlineData("medium", 204, 30, "at-risk", "medium", "resolution_due_soon")]
    [InlineData("medium", 61, null, "breached", "high", "first_response_breached")]
    [InlineData("medium", 241, 30, "breached", "critical", "resolution_breached")]
    public void Open_ticket_verdict_follows_the_nearest_deadline(string priority, int ageMinutes, int? respondedAfter, string status, string risk, string reason)
    {
        var response = respondedAfter is int minutes ? Created.AddMinutes(minutes) : (DateTime?)null;
        var sla = TicketSlaCalculator.Calculate(Created, null, "open", priority, response, Policies, Created.AddMinutes(ageMinutes));
        Assert.Equal((status, risk, reason), (sla.status, sla.riskLevel, sla.reason));
        Assert.Equal(status is "at-risk" or "breached", sla.isActiveRisk);
    }

    [Theory]
    [InlineData(100, 30, "met", "none", "resolved_within_sla")]
    [InlineData(100, 61, "breached", "high", "first_response_breached")]
    [InlineData(241, 30, "breached", "high", "resolution_breached")]
    [InlineData(-1, 30, "unknown", "none", "unverifiable_completion")]
    public void Closed_ticket_verdict_uses_the_completion_time(int completedAfter, int respondedAfter, string status, string risk, string reason)
    {
        var sla = TicketSlaCalculator.Calculate(Created, Created.AddMinutes(completedAfter), "closed", "medium",
            Created.AddMinutes(respondedAfter), Policies, Created.AddDays(5));
        Assert.Equal((status, risk, reason), (sla.status, sla.riskLevel, sla.reason));
        Assert.False(sla.isActiveRisk);
    }

    [Fact]
    public void Joined_visibility_predicates_keep_a_space_after_each_operator()
    {
        // The last line break of a raw string is dropped, so "AND" + "EXISTS(" would become "ANDEXISTS(".
        foreach (var predicate in new[] { SupportOperationsAuthorization.Member, SupportOperationsAuthorization.Manager,
            SupportOperationsAuthorization.Ticket, SupportOperationsAuthorization.Notification })
            Assert.DoesNotMatch(@"\b(AND|OR|WHERE|NOT)(EXISTS|ISNULL)\b", predicate);
    }
}
