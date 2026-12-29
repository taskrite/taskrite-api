using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Application.ForgotPassword;

public sealed class ForgotPasswordService : IForgotPasswordService
{
    private const int ResetTokenBytes = 48;
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ResetTokenLifetime = TimeSpan.FromMinutes(15);

    private readonly IEmailProviderPolicy _emailProvider;
    private readonly IForgotPasswordRepository _repository;
    private readonly IForgotPasswordEmailSender _emailSender;
    private readonly IDistributedRateLimiter _rateLimiter;
    private readonly ILogger<ForgotPasswordService>? _logger;

    public ForgotPasswordService(IForgotPasswordRepository repository, IForgotPasswordEmailSender emailSender, IDistributedRateLimiter rateLimiter, ILogger<ForgotPasswordService>? logger = null, IEmailProviderPolicy? emailProvider = null)
    {
        _emailProvider = emailProvider ?? EmailProviderPolicy.Smtp;
        _repository = repository;
        _emailSender = emailSender;
        _rateLimiter = rateLimiter;
        _logger = logger;
    }

    public async Task<OperationResult<ForgotPasswordSuccessResponseDto>> SendCodeAsync(SendCodeDto dto, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Email))
                return OperationResult<ForgotPasswordSuccessResponseDto>.Validation("Email address is required.");

            var email = dto.Email.Trim().ToLowerInvariant();
            var dimensions = AuthAttemptBudget.Dimensions(email, clientIp);
            var rateLimit = await AuthAttemptBudget.ConsumeAsync(_rateLimiter, RateLimitPolicyNames.ForgotPasswordSendCode, dimensions, 5, TimeSpan.FromMinutes(10), cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<ForgotPasswordSuccessResponseDto>.TooManyRequests($"Too many attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            const string response = "If your account exists, a verification code will be sent to your email address.";
            var user = await _repository.GetUserByEmailAsync(email, cancellationToken);
            if (user == null)
                return Success(response);

            // Admission has already been atomically consumed, including unknown accounts.
            try
            {
                var smtpSettings = _emailProvider.RequiresSmtpSettings
                    ? await _repository.GetActiveSmtpSettingsAsync(cancellationToken) ?? throw new InvalidOperationException("SMTP configuration unavailable.")
                    : null;
                var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
                await _repository.CreateCodeAsync(user.UserId, email, code, TurkeyTime.Now.Add(CodeLifetime), cancellationToken);
                await _emailSender.SendResetCodeAsync(smtpSettings, dto.Email.Trim(), user.Name, code, DateTime.UtcNow.Add(CodeLifetime), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                // Do not disclose account existence through delivery/configuration failures.
                // Never log address, code, token, SMTP configuration or exception contents.
                _logger?.LogError("Password recovery delivery failed. FailureType={FailureType}", FailureCode.Of(error));
            }
            return Success(response);
        }
        catch (StorageValidationException error) { return OperationResult<ForgotPasswordSuccessResponseDto>.Validation(error.Message); }
    }

    public async Task<OperationResult<ResetTokenDto>> VerifyCodeAsync(VerifyCodeDto dto, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.Code))
                return OperationResult<ResetTokenDto>.Validation("Email and verification code are required.");

            var email = dto.Email.Trim().ToLowerInvariant();
            var dimensions = AuthAttemptBudget.Dimensions(email, clientIp);
            var rateLimit = await AuthAttemptBudget.ConsumeAsync(_rateLimiter, RateLimitPolicyNames.ForgotPasswordVerifyCode, dimensions, 5, TimeSpan.FromMinutes(10), cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<ResetTokenDto>.TooManyRequests($"Too many verification attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            var resetToken = UrlSafeToken.Generate(ResetTokenBytes);
            var userId = await _repository.VerifyCodeAsync(email, dto.Code.Trim(), resetToken, TurkeyTime.Now.Add(ResetTokenLifetime), cancellationToken);
            if (!userId.HasValue)
            {
                return OperationResult<ResetTokenDto>.Validation("The verification code is invalid or has expired.");
            }

            return OperationResult<ResetTokenDto>.Success(new ResetTokenDto
            {
                message = "Code verified.",
                resetToken = resetToken
            });
        }
        catch (StorageValidationException error) { return OperationResult<ResetTokenDto>.Validation(error.Message); }
    }

    public async Task<OperationResult<ForgotPasswordSuccessResponseDto>> ResetPasswordAsync(ResetPasswordDto dto, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.ResetToken) || string.IsNullOrWhiteSpace(dto.NewPassword))
                return OperationResult<ForgotPasswordSuccessResponseDto>.Validation("All fields are required.");

            if (dto.NewPassword != dto.ConfirmPassword)
                return OperationResult<ForgotPasswordSuccessResponseDto>.Validation("Passwords do not match.");

            if (dto.NewPassword.Length < 8)
                return OperationResult<ForgotPasswordSuccessResponseDto>.Validation("Password must be at least 8 characters.");

            var email = dto.Email.Trim().ToLowerInvariant();
            var dimensions = AuthAttemptBudget.Dimensions(email, clientIp);
            var rateLimit = await AuthAttemptBudget.ConsumeAsync(_rateLimiter, RateLimitPolicyNames.ForgotPasswordResetPassword, dimensions, 5, TimeSpan.FromMinutes(15), cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<ForgotPasswordSuccessResponseDto>.TooManyRequests($"Too many password reset attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            var resetError = await _repository.CompletePasswordResetAsync(email, dto.ResetToken.Trim(), PasswordHasher.HashPassword(dto.NewPassword), cancellationToken);
            if (resetError != null)
            {
                return OperationResult<ForgotPasswordSuccessResponseDto>.Validation(resetError);
            }

            return Success("Your password has been updated.");
        }
        catch (StorageValidationException error) { return OperationResult<ForgotPasswordSuccessResponseDto>.Validation(error.Message); }
    }

    private static OperationResult<ForgotPasswordSuccessResponseDto> Success(string message)
    {
        return OperationResult<ForgotPasswordSuccessResponseDto>.Success(new ForgotPasswordSuccessResponseDto
        {
            Message = message,
            Success = true
        });
    }
}
