using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.Messaging;

namespace TaskRite.Api.Application.Security;

public static class ConfigurationGuard
{
    private static readonly string[] RequiredProductionSettings =
    {
        "Jwt:SecretKey",
        "ConnectionStrings:Default",
        "ConnectionStrings:Dashboard"
    };

    public static void Validate(IConfiguration configuration, IWebHostEnvironment environment)
    {
        // HMAC configuration must fail before startup, including Development; no SQL is opened.
        _ = new RefreshTokenFingerprintPolicy(configuration);
        NotificationOutboxContract.RequireCompatibleCapabilities(
            configuration[NotificationOutboxContract.ProducerFlag],
            configuration[NotificationOutboxContract.DispatcherFlag],
            configuration["Tasks:GlobalConcurrency:Enabled"], configuration["Chat:DurableMessages:Enabled"]);
        if (environment.IsDevelopment())
        {
            return;
        }

        _ = new LoginOtpProtection(configuration);
        if (configuration.GetValue<bool>("Auth:LoginOtp:TestOnlyKeys"))
            throw new InvalidOperationException("Test-only login OTP keys are forbidden outside Development.");

        foreach (var key in RequiredProductionSettings)
        {
            var value = configuration[key];
            if (IsMissingOrPlaceholder(value))
            {
                throw new InvalidOperationException($"Production configuration value '{key}' must be supplied via environment variable or deployment secret.");
            }
        }

        var jwtSecret = configuration["Jwt:SecretKey"];
        if (jwtSecret!.Length < 32)
        {
            throw new InvalidOperationException("Production JWT secret must be at least 32 characters.");
        }

        var messagingProvider = configuration["Messaging:Provider"];
        if (string.Equals(messagingProvider, "RabbitMQ", StringComparison.OrdinalIgnoreCase)
            && IsMissingOrPlaceholder(configuration["Messaging:RabbitMQ:Password"]))
        {
            throw new InvalidOperationException("RabbitMQ password must be supplied via environment variable or deployment secret when Messaging:Provider is RabbitMQ.");
        }

        if (configuration.GetValue<bool>("GitLab:AllowUnsafeCertificateValidation"))
        {
            throw new InvalidOperationException("GitLab:AllowUnsafeCertificateValidation cannot be enabled outside Development.");
        }

        ValidateBase64Key(configuration, "GitLab:TokenProtection:EncryptionKey", 32);

        if (!configuration.GetValue<bool>("AdminAuth:RequireMfa")
            && !configuration.GetValue<bool>("AdminAuth:AllowPasswordOnlyInProduction"))
        {
            throw new InvalidOperationException("AdminAuth:RequireMfa must be enabled outside Development unless AdminAuth:AllowPasswordOnlyInProduction is explicitly enabled.");
        }

        if (configuration.GetValue<bool>("AdminAuth:RequireMfa"))
        {
            ValidateBase64Key(configuration, "AdminAuth:MfaSecretProtection:EncryptionKey", 32);
        }

        if (!string.IsNullOrWhiteSpace(configuration["Billing:CheckoutUrl"])
            && IsMissingOrPlaceholder(configuration["Billing:PaymentCallbackSecret"]))
        {
            throw new InvalidOperationException("Billing:PaymentCallbackSecret must be supplied via environment variable or deployment secret when Billing:CheckoutUrl is configured.");
        }

        if (configuration.GetValue<bool>("Billing:LegacyPaymentCallback:Enabled")
            && IsMissingOrPlaceholder(configuration["Billing:PaymentCallbackSecret"]))
        {
            throw new InvalidOperationException("Billing:PaymentCallbackSecret must be supplied via environment variable or deployment secret when Billing:LegacyPaymentCallback:Enabled is true.");
        }
        LoginOtpProtection.RequireDeploymentKeySources(configuration);
        _ = new RecoverySecretFingerprintPolicy(configuration);
        RecoverySecretFingerprintPolicy.RequireDeploymentKeySources(configuration);
        if (!configuration.GetValue("Security:RateLimiting:Enabled", true) || !configuration.GetValue("Security:RateLimiting:DenyOnStoreFailure", true))
            throw new InvalidOperationException("Login OTP requires enabled, fail-closed distributed rate limiting outside Development.");
    }

    internal static bool IsMissingOrPlaceholder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var trimmed = value.Trim();
        return trimmed.StartsWith("__", StringComparison.Ordinal)
            || trimmed.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("SET_VIA_ENV", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateBase64Key(IConfiguration configuration, string key, int expectedBytes)
    {
        var value = configuration[key];
        if (IsMissingOrPlaceholder(value))
        {
            throw new InvalidOperationException($"Production configuration value '{key}' must be supplied via environment variable or deployment secret.");
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(value!.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"Production configuration value '{key}' must be a base64-encoded {expectedBytes * 8}-bit key.", ex);
        }

        if (decoded.Length != expectedBytes)
        {
            throw new InvalidOperationException($"Production configuration value '{key}' must be {expectedBytes} bytes.");
        }
    }
}
