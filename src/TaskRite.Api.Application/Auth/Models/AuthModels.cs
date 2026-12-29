using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Auth.Models;

public sealed class LoginRequest
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class RegisterRequest
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Surname { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string WorkspaceName { get; set; } = string.Empty;
}

public sealed class RegisterResponse
{
    public string VerificationDeliveryStatus { get; set; } = "pending";
    public int UserId { get; set; }
    public int AccountId { get; set; }
    public int ProductId { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class LoginResponse
{
    public string AccessToken { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RefreshToken { get; set; }
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Email { get; set; }
}

public sealed class VerifyLoginOtpRequest
{
    public string TempToken { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
}

public sealed class ResendVerificationRequest
{
    public string Username { get; set; } = string.Empty;
}

public sealed class VerifyEmailLinkResponseDto
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}

public sealed class VerifyPasswordRequest
{
    public string Password { get; set; } = string.Empty;
}

public sealed class RefreshTokenRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class AuthTokenResponse
{
    public string AccessToken { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RefreshToken { get; set; }
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Email { get; set; }
}

public sealed class VerifyEmailResponseDto
{
    public string TempToken { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class AuthUserRecord
{
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public int RoleId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsEmailVerified { get; set; }
}

public sealed class AuthVerificationUserRecord
{
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string WorkspaceName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsEmailVerified { get; set; }
    public bool HasWorkspace { get; set; }
}

public sealed class AuthOtpUserRecord
{
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public int RoleId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}

public sealed class AuthRefreshUserRecord
{
    public Guid AuthSessionId { get; set; }
    public long AuthSecurityVersion { get; set; }
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public int RoleId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}

public sealed class AuthSmtpSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool EnableSsl { get; set; } = true;
    public string FromEmail { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
}
public sealed class AuthSuccessResponseDto
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}

