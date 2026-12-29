using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class NotificationOutboxFormatTests
{
    private static readonly NotificationOutboxScope Assigned = new(1, 2, "task-assigned", 3, "revision:0x01:recipient:7");
    private static readonly CreateNotificationMessage Valid = new() { UserIds = [7, 5, 7], Title = "T", Content = "C", ActionUrl = "/crm/products/2/tasks/3" };

    [Fact]
    public void Canonical_message_has_the_event_id_and_ordered_distinct_recipients()
    {
        var canonical = NotificationOutboxContract.Canonical(Valid, Assigned);

        Assert.Equal(NotificationOutboxContract.EventId(Assigned), canonical.MessageId);
        Assert.Equal([5, 7], canonical.UserIds);
        Assert.Equal(DateTime.UnixEpoch, canonical.CreatedAtUtc);
        Assert.Equal(Assigned, canonical.Outbox);
    }

    public static TheoryData<CreateNotificationMessage> Refused => new()
    {
        Valid with { UserIds = [] },
        Valid with { UserIds = [0] },
        Valid with { UserIds = Enumerable.Range(1, 513).ToArray() },
        Valid with { ProductId = 2 },
        Valid with { Title = new string('t', 201) },
        Valid with { Content = new string('c', 2001) },
        Valid with { Category = "other" },
        Valid with { SupportTicketId = 3 },
        Valid with { ActorUsername = new string('u', 101) },
        Valid with { ActorDisplayName = new string('d', 201) },
        Valid with { ActorAvatarUrl = "/avatar" },
        Valid with { ActionUrl = "https://attacker.fixture.test/crm/" },
        Valid with { ActionUrl = "/crm/?next=https://attacker.fixture.test" },
        Valid with { ActionUrl = "/crm/\\attacker" },
        Valid with { ActionUrl = "/crm/" + new string('a', 496) },
        Valid with { CreatedAtUtc = DateTime.SpecifyKind(DateTime.UnixEpoch, DateTimeKind.Local) }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Message_outside_the_format_is_refused(CreateNotificationMessage message)
        => Assert.Throws<NotificationOutboxUnavailableException>(() => NotificationOutboxContract.Canonical(message, Assigned));

    [Fact]
    public void Audit_event_has_no_recipients()
    {
        var audit = Assigned with { EventType = "task-deleted-audit" };

        Assert.Empty(NotificationOutboxContract.Canonical(new CreateNotificationMessage(), audit).UserIds);
        Assert.Throws<NotificationOutboxUnavailableException>(() => NotificationOutboxContract.Canonical(Valid, audit));
    }
}
