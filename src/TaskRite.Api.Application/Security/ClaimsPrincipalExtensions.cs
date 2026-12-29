using System.Security.Claims;

namespace TaskRite.Api.Application.Security;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The signed-in user's id, or 0 when the token carries no usable id.</summary>
    public static int GetUserId(this ClaimsPrincipal user)
    {
        var claim = user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("nameid") ?? user.FindFirst("sub");
        return int.TryParse(claim?.Value, out var userId) ? userId : 0;
    }
}
