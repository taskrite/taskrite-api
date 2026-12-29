using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Authorization;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class NotificationRecipientScopeTests
{
    [Theory]
    [InlineData("/tasks?productId=12&taskId=4", 12)]
    [InlineData("/crm/products/12/tasks/4", 12)]
    [InlineData("/crm/calendar?eventId=1&productId=12", 12)]
    [InlineData("/crm/products/12?productId=12", 12)]
    [InlineData("/crm/products", null)]
    [InlineData("/crm/products/12?productId=13", null)]
    [InlineData("/tasks?productId=12&productId=13", null)]
    [InlineData("/tasks?productId=-12", null)]
    [InlineData("/tasks?productId=bad", null)]
    public void Scope_is_positive_unambiguous_and_preserves_personal_destinations(string url, int? expected)
        => Assert.Equal(expected, NotificationRecipientAccess.ProductId(url));

    [Fact]
    public void Explicit_scope_is_bound_without_changing_the_destination_path()
    {
        Assert.Equal("/crm/dashboard?taskId=4&productId=12", NotificationRecipientAccess.BindProduct("/crm/dashboard?taskId=4", 12));
        Assert.Equal("/crm/products", NotificationRecipientAccess.BindProduct("/crm/products", 0));
        Assert.Throws<MessageDeliveryException>(() => NotificationRecipientAccess.BindProduct("/tasks?productId=13", 12));
        Assert.True(NotificationRecipientAccess.RequiresProduct("calendar-clock", null));
        Assert.False(NotificationRecipientAccess.RequiresProduct("users", "/crm/products"));
    }
}
