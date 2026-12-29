using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public class PersonalWorkNotificationTests
{
    [Theory]
    [InlineData(1, 0, 2, 1)]
    [InlineData(1, 2, 3, 2)]
    [InlineData(1, 2, 0, 1)]
    [InlineData(1, 2, 2, 0)]
    [InlineData(1, 0, 1, 0)]
    [InlineData(2, 2, 3, 1)]
    public void PersonalRecipientsUseIdentityAndExcludeActor(int actor, int previous, int next, int expected)
    {
        var recipients = PersonalWorkNotifications.AssignmentRecipients(actor, previous == 0 ? null : previous, next == 0 ? null : next);
        Assert.Equal(expected, recipients.Count);
        Assert.DoesNotContain(recipients, r => r.UserId == actor);
        Assert.Equal(recipients.Count, recipients.Select(r => r.UserId).Distinct().Count());
    }
}
