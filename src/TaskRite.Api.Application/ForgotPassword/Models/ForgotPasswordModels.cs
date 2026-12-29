namespace TaskRite.Api.Application.ForgotPassword.Models;

public sealed class SendCodeDto
{
    public string? Email { get; set; }
}

public sealed class VerifyCodeDto
{
    public string? Email { get; set; }
    public string? Code { get; set; }
}

public sealed class ResetPasswordDto
{
    public string? Email { get; set; }
    public string? ResetToken { get; set; }
    public string? NewPassword { get; set; }
    public string? ConfirmPassword { get; set; }
}

public sealed class ForgotPasswordUser
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class ForgotPasswordSmtpSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool EnableSsl { get; set; } = true;
    public string FromEmail { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
}
public sealed class ResetTokenDto
{
    public string message { get; set; } = string.Empty;
    public string resetToken { get; set; } = string.Empty;
}

public sealed class ForgotPasswordSuccessResponseDto
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}

