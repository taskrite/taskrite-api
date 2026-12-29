using System.Security.Claims;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Application.Chat;

/// <summary>
/// The person making a chat request. <see cref="UserId"/> is 0 for a system administrator too:
/// administrator ids may equal the id of an unrelated normal user.
/// </summary>
public sealed record ChatCaller(int UserId, string? Username)
{
    public static ChatCaller From(ClaimsPrincipal user)
        => new(IdentityRealm.IsSystemAdmin(user) ? 0 : user.GetUserId(), user.Identity?.Name);
}
