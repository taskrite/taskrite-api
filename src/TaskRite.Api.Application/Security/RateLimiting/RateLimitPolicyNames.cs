namespace TaskRite.Api.Application.Security.RateLimiting;

public static class RateLimitPolicyNames
{
    public const string AuthLogin = "auth.login";
    public const string AuthLoginOtp = "auth.login-otp";
    public const string AuthLoginOtpIp = "auth.login-otp.ip";
    public const string AuthLoginOtpUser = "auth.login-otp.user";
    public const string AuthLoginOtpSend = "auth.login-otp-send";
    public const string AuthEmailVerification = "auth.email-verification";
    public const string AuthEmailVerificationCooldown = "auth.email-verification.cooldown";
    public const string AuthEmailVerificationIdentifier = "auth.email-verification.identifier";
    public const string AuthVerifyPassword = "auth.verify-password";
    public const string AccountChangePassword = "account.change-password";
    public const string AuthRegisterIp = "auth.register.ip";
    public const string AuthRegisterIdentifier = "auth.register.identifier";
    public const string AuthRefreshIp = "auth.refresh.ip";
    public const string ForgotPasswordSendCode = "auth.forgot-password.send-code";
    public const string ForgotPasswordVerifyCode = "auth.forgot-password.verify-code";
    public const string ForgotPasswordResetPassword = "auth.forgot-password.reset-password";
    public const string AdminLoginIdentifier = "admin.login.identifier";
    public const string AdminLoginIp = "admin.login.ip";
    public const string AdminRefreshIp = "admin.refresh.ip";
    public const string CustomerPortalSession = "customer-portal.session";
    public const string CustomerPortalCreateTicket = "customer-portal.create-ticket";
    public const string CustomerPortalSendMessage = "customer-portal.send-message";
    public const string CustomerPortalUpload = "customer-portal.upload";
    public const string CustomerPortalDownload = "customer-portal.download";
}
