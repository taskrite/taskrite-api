using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Admin.Models;

public sealed class SystemAdminLoginRequest
{
    public string UsernameOrEmail { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? MfaCode { get; set; }

    public void Normalize()
    {
        UsernameOrEmail = UsernameOrEmail.Trim();
        MfaCode = string.IsNullOrWhiteSpace(MfaCode) ? null : MfaCode.Trim();
    }
}

public sealed class SystemAdminAuthResponse
{
    public string AccessToken { get; set; } = string.Empty;
    public int AdminId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Role { get; set; } = "system_admin";
    [JsonIgnore]
    public string? RefreshToken { get; set; }
}

public sealed class SystemAdminRefreshRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class SystemAdminRecord
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool RequirePasswordChange { get; set; }
    public bool MfaEnabled { get; set; }
    public string? MfaSecretProtected { get; set; }
}

