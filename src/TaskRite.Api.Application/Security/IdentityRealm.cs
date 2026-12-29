using System.Security.Claims;
namespace TaskRite.Api.Application.Security;

// Role comes from the already signature/issuer/audience/session-validated principal.
// It is NOT a frontend role or a product role; product capabilities remain separate.
public static class IdentityRealm
{
    public const string NormalUserOnly = "NormalUserOnly";
    public const string SystemAdminOnly = "SystemAdminOnly";
    public static bool IsSystemAdmin(ClaimsPrincipal? principal) => principal?.Identity?.IsAuthenticated == true
        && principal.IsInRole("system_admin");
    public static bool IsNormalUser(ClaimsPrincipal? principal) => principal?.Identity?.IsAuthenticated == true
        && !principal.IsInRole("system_admin")
        && (principal.IsInRole("user") || principal.IsInRole("admin") || principal.IsInRole("cto"));
    public static int NormalUserId(ClaimsPrincipal? principal)
    {
        if (!IsNormalUser(principal))
            return 0;
        var value = principal!.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("nameid") ?? principal.FindFirstValue("sub");
        return int.TryParse(value, out var id) && id > 0 ? id : 0;
    }
}
