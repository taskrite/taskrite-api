using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Controllers;

namespace TaskRite.Api.Tests;

/// <summary>A chat controller for a test user; a test passes only the services its action uses.</summary>
internal static class ChatControllerTestHost
{
    public static ChatController Create(
        IEnumerable<Claim> claims,
        IChatConversationService? conversations = null,
        IChatConversationPreferenceService? preferences = null,
        IChatGroupService? groups = null,
        IChatMessageSender? messageSender = null)
        => new(conversations!, preferences!, groups!, null!, null!, messageSender!, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Synthetic")) }
            }
        };
}
