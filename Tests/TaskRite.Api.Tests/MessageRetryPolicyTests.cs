using System.Text.Json;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MessageRetryPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 4)]
    [InlineData(2, 8)]
    [InlineData(4, 30)]
    public void Notification_is_retried_with_a_growing_and_bounded_delay(int retryCount, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), Delay(new CreateNotificationMessage(), new IOException(), retryCount, maxRetries: 5));

    [Fact]
    public void Notification_is_dead_lettered_when_its_retries_are_used_up()
        => Assert.Null(Delay(new CreateNotificationMessage(), new IOException(), retryCount: 3, maxRetries: 3));

    [Fact]
    public void Notification_is_dead_lettered_after_a_permanent_failure()
        => Assert.Null(Delay(new CreateNotificationMessage(), new MessageDeliveryException(DeliveryOutcome.PermanentFailure), 0, 3));

    [Fact]
    public void Unreadable_message_is_dead_lettered()
        => Assert.Null(Delay(null, new JsonException(), 0, 3));

    [Fact]
    public void Email_is_retried_only_when_it_certainly_was_not_sent()
    {
        var email = new SendEmailMessage { CreatedAtUtc = Now };
        Assert.Equal(TimeSpan.FromSeconds(2), Delay(email, new MessageDeliveryException(DeliveryOutcome.TransientFailure), 0, 3));
        Assert.Null(Delay(email, new MessageDeliveryException(DeliveryOutcome.Unknown), 0, 3));
        Assert.Null(Delay(email, new IOException(), 0, 3));
    }

    private static TimeSpan? Delay(object? message, Exception error, int retryCount, int maxRetries)
        => MessageRetryPolicy.Delay(message, error, retryCount, maxRetries, Now);
}
