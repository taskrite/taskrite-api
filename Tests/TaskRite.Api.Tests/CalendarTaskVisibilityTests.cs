using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Infrastructure.Calendar;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CalendarTaskVisibilityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Task_permission_revocation_removes_all_link_metadata_without_hiding_calendar_event(bool allowed)
    {
        CalendarEventDto[] events =
        [
            new() { Id = 1, ProductId = 10, Title = "Visible meeting", RelatedTaskId = 11, RelatedTaskTitle = "Private task", IsTaskBacked = true },
            new CalendarEventDetailDto { Id = 2, ProductId = 10, Title = "Visible detail", RelatedTaskId = 12, RelatedTaskTitle = "Foreign task", IsTaskBacked = true }
        ];
        IReadOnlySet<int> readable = allowed ? new HashSet<int> { 11 } : new HashSet<int>();
        CalendarTaskVisibility.Redact(events, readable);
        Assert.Equal("Visible meeting", events[0].Title);
        Assert.Equal("Visible detail", events[1].Title);
        Assert.Null(events[1].RelatedTaskId);
        Assert.Null(events[1].RelatedTaskTitle);
        Assert.False(events[1].IsTaskBacked);
        if (allowed)
        {
            Assert.Equal(11, events[0].RelatedTaskId);
            Assert.Equal("Private task", events[0].RelatedTaskTitle);
            Assert.True(events[0].IsTaskBacked);
        }
        else
        {
            Assert.All(events, e =>
            {
                Assert.Null(e.RelatedTaskId);
                Assert.Null(e.RelatedTaskTitle);
                Assert.False(e.IsTaskBacked);
            });
        }
    }

    [Fact]
    public void Invitations_and_inconsistent_null_links_never_keep_denied_titles()
    {
        CalendarInvitationDto[] invitations =
        [
            new() { EventId = 1, Title = "Invitation", RelatedTaskId = 3, RelatedTaskTitle = "Denied" },
            new() { EventId = 2, RelatedTaskTitle = "Orphan metadata" },
            new() { EventId = 3, RelatedTaskId = 5, RelatedTaskTitle = "Allowed" }
        ];
        CalendarTaskVisibility.Redact(invitations, new HashSet<int> { 5 });
        Assert.Equal("Invitation", invitations[0].Title);
        Assert.Null(invitations[0].RelatedTaskId);
        Assert.Null(invitations[0].RelatedTaskTitle);
        Assert.Null(invitations[1].RelatedTaskTitle);
        Assert.Equal(5, invitations[2].RelatedTaskId);
        Assert.Equal("Allowed", invitations[2].RelatedTaskTitle);
    }
}
