using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Application.Auth;

/// <summary>
/// Sends the emails that follow a registration: the verification link and, once verified, the welcome mail.
/// Neither may fail the account operation that triggered it, so problems are reported as a status or ignored.
/// </summary>
internal sealed class AccountEmailNotifier
{
    /// <summary>Validity of a verification link.</summary>
    public static readonly TimeSpan VerificationLinkLifetime = TimeSpan.FromHours(48);
    private const int VerificationTokenBytes = 48;
    private const string VerificationDelivery = "verification";

    private readonly IAuthRepository _repository;
    private readonly IAuthEmailSender _emailSender;
    private readonly IEmailProviderPolicy _emailProvider;
    private readonly IEmailDeliveryTracker? _delivery;
    private readonly IConfiguration _configuration;
    private readonly ILogger _logger;

    public AccountEmailNotifier(
        IAuthRepository repository,
        IAuthEmailSender emailSender,
        IEmailProviderPolicy emailProvider,
        IEmailDeliveryTracker? delivery,
        IConfiguration configuration,
        ILogger logger)
    {
        _repository = repository;
        _emailSender = emailSender;
        _emailProvider = emailProvider;
        _delivery = delivery;
        _configuration = configuration;
        _logger = logger;
    }

    public static string NewVerificationToken() => UrlSafeToken.Generate(VerificationTokenBytes);

    /// <summary>Returns the delivery status: the tracker's own status, "throttled", "pending" or "failed".</summary>
    public async Task<string> SendVerificationLinkAsync(int userId, string email, string displayName, CancellationToken cancellationToken)
    {
        Guid? attempt = null;
        var handedOff = false;
        try
        {
            var delivery = _delivery ?? throw new InvalidOperationException("Email delivery tracker required.");
            attempt = await delivery.BeginAsync(VerificationDelivery, userId, cancellationToken);
            if (!attempt.HasValue)
                return "throttled";
            var token = await _repository.EnsureEmailVerificationTokenAsync(userId, NewVerificationToken(), TurkeyTime.Now.Add(VerificationLinkLifetime), cancellationToken);
            var smtp = _emailProvider.RequiresSmtpSettings
                ? await _repository.GetActiveSmtpSettingsAsync(cancellationToken) ?? throw new InvalidOperationException("SMTP configuration unavailable.")
                : null;
            await _emailSender.SendEmailVerificationAsync(smtp, email, displayName, BuildVerificationUrl(token), cancellationToken, attempt, userId);
            handedOff = true;
            await delivery.QueuedAsync(VerificationDelivery, userId, attempt.Value, CancellationToken.None);
            return await delivery.StatusAsync(VerificationDelivery, userId, CancellationToken.None);
        }
        catch (Exception error)
        {
            // Account creation has already committed. Tracking failure cannot undo it,
            // and an accepted handoff must not be described as a definite send failure.
            var outcomeUnknown = error is MessageDeliveryException { Outcome: DeliveryOutcome.Unknown };
            if (attempt.HasValue && !handedOff && !outcomeUnknown && _delivery != null)
                await TryRecordFailureAsync(_delivery, userId, attempt.Value);
            _logger.LogWarning("Verification email request incomplete. UserId={UserId} FailureType={FailureType}", userId, FailureCode.Of(error));
            return handedOff || outcomeUnknown || !attempt.HasValue ? "pending" : "failed";
        }
    }

    public async Task TrySendWelcomeAsync(AuthVerificationUserRecord user, CancellationToken cancellationToken)
    {
        try
        {
            var smtp = _emailProvider.RequiresSmtpSettings ? await _repository.GetActiveSmtpSettingsAsync(cancellationToken) : null;
            if (_emailProvider.RequiresSmtpSettings && smtp == null)
                return;

            var displayName = string.IsNullOrWhiteSpace(user.Name) ? user.Username : user.Name;
            await _emailSender.SendWelcomeAsync(smtp, user.Email, displayName, user.AccountName, user.WorkspaceName, user.HasWorkspace, cancellationToken);
        }
        catch
        {
            // Welcome email delivery should not rollback a completed email verification.
        }
    }

    private async Task TryRecordFailureAsync(IEmailDeliveryTracker delivery, int userId, Guid attempt)
    {
        try
        {
            await delivery.FailedAsync(VerificationDelivery, userId, attempt, CancellationToken.None);
        }
        catch (Exception trackingError)
        {
            _logger.LogWarning("Verification email tracking failed. UserId={UserId} FailureType={FailureType}", userId, FailureCode.Of(trackingError));
        }
    }

    private string BuildVerificationUrl(string token)
        => $"{FrontendAddress.BaseUrl(_configuration)}/verify-email?token={Uri.EscapeDataString(token)}";
}
