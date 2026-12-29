using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Messages;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MessagesControllerResponseTests
{
    [Fact]
    public async Task Every_action_reports_an_unexpected_failure_with_its_own_text()
    {
        var controller = new MessagesController(RemediationProxy.Stub<IMessageService>(
            (_, _) => throw new InvalidOperationException("synthetic")));

        AssertFailure("Something went wrong. Please try again.", await controller.GetUserMessages(1));
        AssertFailure("Something went wrong. Please try again.", await controller.GetUnreadCount(1));
        AssertFailure("Something went wrong. Please try again.", await controller.MarkAsRead(1));
        AssertFailure("Failed to mark all messages as read", await controller.MarkAllAsRead(1));
        AssertFailure("Failed to delete message", await controller.DeleteMessage(1));
    }

    private static void AssertFailure(string message, IActionResult result)
    {
        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, response.StatusCode);
        Assert.Equal(message, Assert.IsType<ErrorResponseDto>(response.Value).Message);
    }
}
