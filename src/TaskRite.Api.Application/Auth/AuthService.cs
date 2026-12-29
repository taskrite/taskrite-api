using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Application.Auth;

public sealed class AuthService : IAuthService
{
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(7);
    private const int LoginChallengeTokenBytes = 32;
    // Attempts per address and username, and over all addresses. The second one is high: it stops guessing from many
    // addresses, but a stranger with one address cannot use it up and keep the owner from signing in.
    private const int LoginAttemptsPerAddress = 5;
    private const int LoginAttemptsPerAccount = 50;
    private static readonly TimeSpan LoginAttemptWindow = TimeSpan.FromMinutes(10);
    private const int LoginOtpSendLimit = 3;
    private static readonly TimeSpan LoginOtpSendWindow = TimeSpan.FromMinutes(15);
    // The same answer for unknown, inactive, verified and unverified accounts.
    private const string VerificationLinkSentMessage = "If your account is not verified, a new verification link was sent to your email address.";

    private readonly IEmailProviderPolicy _emailProvider;
    private readonly IAuthRepository _repository;
    private readonly RefreshTokenFingerprintPolicy _refreshTokens;
    private readonly IAuthEmailSender _emailSender;
    private readonly IDistributedRateLimiter _rateLimiter;
    private readonly IAuthTokenService _tokenService;
    private readonly IEntitlementService _entitlements;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuthService> _logger;
    private readonly AccountEmailNotifier _accountEmails;

    public AuthService(
        IAuthRepository repository,
        IAuthEmailSender emailSender,
        IDistributedRateLimiter rateLimiter,
        IAuthTokenService tokenService,
        IEntitlementService entitlements,
        IConfiguration configuration,
        IEmailDeliveryTracker? delivery = null,
        ILogger<AuthService>? logger = null,
        RefreshTokenFingerprintPolicy? refreshTokens = null,
        IEmailProviderPolicy? emailProvider = null)
    {
        _emailProvider = emailProvider ?? new EmailProviderPolicy(configuration);
        _repository = repository;
        _refreshTokens = refreshTokens ?? new RefreshTokenFingerprintPolicy(configuration);
        _emailSender = emailSender;
        _rateLimiter = rateLimiter;
        _tokenService = tokenService;
        _entitlements = entitlements;
        _configuration = configuration;
        _logger = logger ?? NullLogger<AuthService>.Instance;
        _accountEmails = new AccountEmailNotifier(repository, emailSender, _emailProvider, delivery, configuration, _logger);
    }

    public async Task<OperationResult<RegisterResponse>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_entitlements.Mode != DeploymentMode.SaaS)
                return OperationResult<RegisterResponse>.Forbidden("Self registration is only available in SaaS mode.");

            if (request == null)
                return OperationResult<RegisterResponse>.Validation("Invalid request.");

            NormalizeRegistration(request);
            if (ValidateRegistration(request) is { } invalid)
                return OperationResult<RegisterResponse>.Validation(invalid);

            if (await _repository.UsernameExistsAsync(request.Username, cancellationToken))
                return OperationResult<RegisterResponse>.Conflict("This username is already in use.");

            if (await _repository.EmailExistsAsync(request.Email, cancellationToken))
                return OperationResult<RegisterResponse>.Conflict("This email address is already in use.");

            var accountSlug = BuildAccountSlug(request.AccountName);
            var verificationToken = AccountEmailNotifier.NewVerificationToken();
            var verificationTokenExpiry = TurkeyTime.Now.Add(AccountEmailNotifier.VerificationLinkLifetime);
            var displayName = BuildDisplayName(request.Name, request.Surname, request.Username);

            RegisterResponse response;
            try
            {
                response = await _repository.RegisterSelfServeAccountAsync(
                    request,
                    PasswordHasher.HashPassword(request.Password),
                    accountSlug,
                    verificationToken,
                    verificationTokenExpiry,
                    cancellationToken);
            }
            catch (ProductNameValidationException error) { return OperationResult<RegisterResponse>.Validation(error.Message); }
            catch (RegistrationConflictException error) { return OperationResult<RegisterResponse>.Conflict(error.Message); }
            response.VerificationDeliveryStatus = await _accountEmails.SendVerificationLinkAsync(response.UserId, request.Email, displayName, cancellationToken);
            response.Message = response.VerificationDeliveryStatus switch
            {
                "sent" => "Account created. Verification email sent.",
                "failed" => "Account created. Verification email failed; request a resend from sign in.",
                _ => "Account created. Verification email is pending delivery."
            };
            return OperationResult<RegisterResponse>.Success(response);
        }
        catch (StorageValidationException error) { return OperationResult<RegisterResponse>.Validation(error.Message); }
    }

    public async Task<OperationResult<VerifyEmailResponseDto>> LoginAsync(LoginRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
                return OperationResult<VerifyEmailResponseDto>.Validation("Username and password are required.");

            // Reserve before credential work; successful attempts do not refund this window.
            var dimensions = AuthAttemptBudget.Dimensions(request.Username, clientIp);
            var rateLimit = await AuthAttemptBudget.ConsumeAsync(_rateLimiter, RateLimitPolicyNames.AuthLogin, dimensions, LoginAttemptsPerAddress, LoginAttemptWindow, cancellationToken, LoginAttemptsPerAccount);
            if (!rateLimit.IsAllowed)
                return OperationResult<VerifyEmailResponseDto>.TooManyRequests($"Too many login attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            var user = await _repository.GetUserForLoginAsync(request.Username, cancellationToken);
            if (user != null)
            {
                var accountLimit = await AuthAttemptBudget.AccountAsync(_rateLimiter, RateLimitPolicyNames.AuthLogin, user.UserId, LoginAttemptsPerAccount, LoginAttemptWindow, cancellationToken);
                if (!accountLimit.IsAllowed)
                    return OperationResult<VerifyEmailResponseDto>.TooManyRequests($"Too many login attempts. Retry after {accountLimit.RetryAfterSeconds} seconds.");
            }
            if (user == null || !user.IsActive || string.IsNullOrWhiteSpace(user.Email) || !PasswordHasher.VerifyPassword(request.Password, user.PasswordHash, out var loginNeedsRehash))
            {
                return OperationResult<VerifyEmailResponseDto>.Unauthorized("Username or password is incorrect.");
            }

            // SEC-004: the upgrade is bound to the hash just verified. If a reset replaced it meanwhile, the old password
            // is no longer the credential: stop here instead of re-writing it or continuing the sign-in.
            if (loginNeedsRehash && !await _repository.UpdatePasswordHashAsync(user.UserId, user.PasswordHash, PasswordHasher.HashPassword(request.Password), cancellationToken))
            {
                return OperationResult<VerifyEmailResponseDto>.Unauthorized("Username or password is incorrect.");
            }

            if (!user.IsEmailVerified)
            {
                return OperationResult<VerifyEmailResponseDto>.Validation("EMAIL_NOT_VERIFIED");
            }

            return await SendLoginOtpAsync(user, cancellationToken);
        }
        catch (StorageValidationException error) { return OperationResult<VerifyEmailResponseDto>.Validation(error.Message); }
    }

    /// <summary>Emails a one-time code to a user whose password was just verified and returns the challenge token.</summary>
    private async Task<OperationResult<VerifyEmailResponseDto>> SendLoginOtpAsync(AuthUserRecord user, CancellationToken cancellationToken)
    {
        // A successful password check must not reset the OTP delivery budget.
        // Key by the authenticated user, so changing IP/username casing cannot bypass it.
        var deliveryDimensions = new[] { new RateLimitDimension("userId", user.UserId.ToString(CultureInfo.InvariantCulture)) };
        var deliveryCheck = await _rateLimiter.CheckAsync(RateLimitPolicyNames.AuthLoginOtpSend, deliveryDimensions, LoginOtpSendLimit, LoginOtpSendWindow, cancellationToken);
        if (!deliveryCheck.IsAllowed)
            return OperationResult<VerifyEmailResponseDto>.TooManyRequests($"Too many verification email requests. Retry in {deliveryCheck.RetryAfterSeconds} seconds.");

        // Do not invalidate the previous challenge when mail configuration is unavailable. This check runs before the
        // delivery budget is spent: a sign-in that cannot send a code must not lock the person out of the next one.
        var smtp = _emailProvider.RequiresSmtpSettings ? await _repository.GetActiveSmtpSettingsAsync(cancellationToken) : null;
        if (_emailProvider.RequiresSmtpSettings && smtp == null)
            return OperationResult<VerifyEmailResponseDto>.ServiceUnavailable("Verification email is temporarily unavailable. Please try again later.");

        // Spend the budget right before a code is created. Consume re-checks atomically, so concurrent sign-ins that all
        // passed the check above still cannot exceed three codes per window. A failed dispatch keeps the permit spent:
        // the provider may have delivered the code.
        var deliveryLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthLoginOtpSend, deliveryDimensions, LoginOtpSendLimit, LoginOtpSendWindow, cancellationToken);
        if (!deliveryLimit.IsAllowed)
            return OperationResult<VerifyEmailResponseDto>.TooManyRequests($"Too many verification email requests. Retry in {deliveryLimit.RetryAfterSeconds} seconds.");

        // Replacement and invalidation are atomic in the repository.
        var code = LoginOtpProtection.GenerateCode();
        var tempToken = UrlSafeToken.Generate(LoginChallengeTokenBytes);
        var otpTtl = LoginOtpProtection.Ttl(_configuration);
        var otpExpiry = TurkeyTime.Now.Add(otpTtl);
        await _repository.CreateLoginOtpAsync(user.UserId, code, tempToken, otpExpiry, cancellationToken);

        try
        {
            // One dispatch only: retrying here could deliver multiple challenges or overstate receipt.
            await _emailSender.SendLoginOtpAsync(smtp, user.Email, user.Name, code, DateTime.UtcNow.Add(otpTtl), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            _logger.LogWarning("LoginOtpDispatchFailed FailureType={FailureType}", FailureCode.Of(error));
            return OperationResult<VerifyEmailResponseDto>.ServiceUnavailable("Verification email is temporarily unavailable. Please try again later.");
        }

        return OperationResult<VerifyEmailResponseDto>.Success(new VerifyEmailResponseDto
        {
            TempToken = tempToken,
            Message = "Sending the verification code has started."
        });
    }

    public async Task<OperationResult<AuthSuccessResponseDto>> ResendVerificationAsync(ResendVerificationRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Username))
            return Success(VerificationLinkSentMessage);

        var username = request.Username.Trim();
        var dimensions = AuthAttemptBudget.Dimensions(username, clientIp);
        var rateLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthEmailVerification, dimensions, 3, TimeSpan.FromMinutes(15), cancellationToken);
        if (!rateLimit.IsAllowed)
            return OperationResult<AuthSuccessResponseDto>.TooManyRequests($"Too many verification link requests. Retry in {rateLimit.RetryAfterSeconds} seconds.");

        // The delivery tracker allows one link per minute and three per 15 minutes for each account. Applying the same
        // limits to every username before the lookup lets a throttled resend be reported (instead of answering "sent"
        // while nothing is sent) without revealing whether the account exists.
        var identifier = new[] { new RateLimitDimension("identifier", username.ToLowerInvariant()) };
        var cooldown = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthEmailVerificationCooldown, identifier, 1, TimeSpan.FromMinutes(1), cancellationToken);
        if (!cooldown.IsAllowed)
            return OperationResult<AuthSuccessResponseDto>.TooManyRequests($"You can request a new verification link in {cooldown.RetryAfterSeconds} seconds.");
        var perIdentifier = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthEmailVerificationIdentifier, identifier, 3, TimeSpan.FromMinutes(15), cancellationToken);
        if (!perIdentifier.IsAllowed)
            return OperationResult<AuthSuccessResponseDto>.TooManyRequests($"Too many verification link requests. Retry in {perIdentifier.RetryAfterSeconds} seconds.");

        var user = await _repository.GetUserForVerificationAsync(username, cancellationToken);
        if (user == null || !user.IsActive || user.IsEmailVerified || string.IsNullOrWhiteSpace(user.Email))
        {
            return Success(VerificationLinkSentMessage);
        }

        var status = await _accountEmails.SendVerificationLinkAsync(user.UserId, user.Email, string.IsNullOrWhiteSpace(user.Name) ? user.Username : user.Name, cancellationToken);
        // Only reachable when the registration email went out less than a minute ago (registration is outside the
        // limits above); the person registering already knows the account exists.
        if (status == "throttled")
            return OperationResult<AuthSuccessResponseDto>.TooManyRequests("You can request a new verification link in 60 seconds.");
        // Other provider/tracker outcomes must not disclose whether the requested account exists.
        return Success(VerificationLinkSentMessage);
    }

    public async Task<OperationResult<VerifyEmailLinkResponseDto>> VerifyEmailAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return OperationResult<VerifyEmailLinkResponseDto>.Validation("Invalid verification link.");

        var user = await _repository.ClaimEmailVerificationTokenAsync(token.Trim(), cancellationToken);
        if (user == null)
            return OperationResult<VerifyEmailLinkResponseDto>.Validation("The verification link is invalid, has expired, or was already used.");

        await _accountEmails.TrySendWelcomeAsync(user, cancellationToken);

        return OperationResult<VerifyEmailLinkResponseDto>.Success(new VerifyEmailLinkResponseDto
        {
            Success = true,
            Message = "Your email address is verified. You can sign in."
        });
    }

    public async Task<OperationResult<LoginResponse>> VerifyLoginOtpAsync(VerifyLoginOtpRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.TempToken) || string.IsNullOrWhiteSpace(request.Code))
                return OperationResult<LoginResponse>.Validation("Invalid request.");

            var dimensions = AuthAttemptBudget.Dimensions(request.TempToken, clientIp);
            var rateLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthLoginOtp, dimensions, 5, TimeSpan.FromMinutes(10), cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<LoginResponse>.TooManyRequests($"Too many verification attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            var ipLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthLoginOtpIp,
                new[] { new RateLimitDimension("ip", clientIp) }, 30, TimeSpan.FromMinutes(10), cancellationToken);
            if (!ipLimit.IsAllowed)
                return OperationResult<LoginResponse>.TooManyRequests("Too many verification attempts. Please try again later.");

            if (!LoginOtpProtection.IsCode(request.Code.Trim()) || request.TempToken.Length > 256)
                return OperationResult<LoginResponse>.Unauthorized("The verification code is invalid or has expired.");

            var userId = await _repository.ClaimLoginOtpAsync(request.TempToken, request.Code.Trim(), cancellationToken);
            if (!userId.HasValue)
            {
                return OperationResult<LoginResponse>.Unauthorized("The verification code is invalid or has expired.");
            }

            var user = await _repository.GetOtpUserAsync(userId.Value, cancellationToken);
            if (user == null)
                return OperationResult<LoginResponse>.Unauthorized("User not found.");

            var role = ToRole(user.RoleId);
            var refreshToken = _tokenService.GenerateRefreshToken();
            var sessionId = await _repository.CreateRefreshTokenAsync(user.UserId, _refreshTokens.ForWrite(refreshToken), TurkeyTime.Now.Add(RefreshTokenLifetime), clientIp, cancellationToken);

            var accessToken = _tokenService.GenerateAccessToken(user.UserId, user.Username, role, sessionId);
            return OperationResult<LoginResponse>.Success(new LoginResponse
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                UserId = user.UserId,
                Username = user.Username,
                Role = role,
                Name = user.Name,
                Email = user.Email
            });
        }
        catch (StorageValidationException error) { return OperationResult<LoginResponse>.Validation(error.Message); }
    }

    public async Task<OperationResult<AuthSuccessResponseDto>> VerifyPasswordAsync(int userId, VerifyPasswordRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            var dimensions = AuthAttemptBudget.Dimensions(userId.ToString(), clientIp);
            var rateLimit = await _rateLimiter.ConsumeAsync(RateLimitPolicyNames.AuthVerifyPassword, dimensions, 5, TimeSpan.FromMinutes(15), cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<AuthSuccessResponseDto>.TooManyRequests($"Too many password verification attempts. Retry in {rateLimit.RetryAfterSeconds} seconds.");

            if (userId == 0)
            {
                return OperationResult<AuthSuccessResponseDto>.Unauthorized("Invalid token");
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Password))
            {
                return OperationResult<AuthSuccessResponseDto>.Validation("Password is required.");
            }

            var user = await _repository.GetPasswordVerificationUserAsync(userId, cancellationToken);
            if (user == null)
            {
                return OperationResult<AuthSuccessResponseDto>.Unauthorized("User not found.");
            }

            if (!PasswordHasher.VerifyPassword(request.Password, user.Value.PasswordHash, out var verifyNeedsRehash))
            {
                return OperationResult<AuthSuccessResponseDto>.Unauthorized("Password is incorrect.");
            }

            if (verifyNeedsRehash && !await _repository.UpdatePasswordHashAsync(userId, user.Value.PasswordHash, PasswordHasher.HashPassword(request.Password), cancellationToken))
            {
                return OperationResult<AuthSuccessResponseDto>.Unauthorized("Password is incorrect.");
            }

            if (!user.Value.IsActive)
            {
                return OperationResult<AuthSuccessResponseDto>.Unauthorized("Your account is not active.");
            }
            return Success("Password verified.");
        }
        catch (StorageValidationException error) { return OperationResult<AuthSuccessResponseDto>.Validation(error.Message); }
    }

    public async Task<OperationResult<AuthTokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, string clientIp, CancellationToken cancellationToken = default)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.RefreshToken))
                return OperationResult<AuthTokenResponse>.Validation("Invalid refresh token");

            var rateLimit = await _rateLimiter.ConsumeAsync(
                RateLimitPolicyNames.AuthRefreshIp,
                new[] { new RateLimitDimension("ip", clientIp) },
                60,
                TimeSpan.FromMinutes(1),
                cancellationToken);
            if (!rateLimit.IsAllowed)
                return OperationResult<AuthTokenResponse>.TooManyRequests($"Too many refresh requests. Retry after {rateLimit.RetryAfterSeconds} seconds.");

            var lookups = _refreshTokens.ForLookup(request.RefreshToken);
            if (lookups.Count == 0)
                return OperationResult<AuthTokenResponse>.Unauthorized("Invalid refresh token");
            var newRefreshToken = _tokenService.GenerateRefreshToken();
            var newStored = _refreshTokens.ForWrite(newRefreshToken);
            (AuthRefreshUserRecord? User, bool Revoked) rotated = (null, false);
            foreach (var lookup in lookups)
            {
                rotated = await _repository.RotateRefreshTokenAsync(lookup, newStored, TurkeyTime.Now.Add(RefreshTokenLifetime), clientIp, cancellationToken);
                if (rotated.User is not null)
                    break; // Repository atomically contains a consumed-token replay within its own sid.
            }

            if (rotated.User == null || !rotated.Revoked)
                return OperationResult<AuthTokenResponse>.Unauthorized("Invalid refresh token");

            var role = ToRole(rotated.User.RoleId);
            var accessToken = _tokenService.GenerateAccessToken(rotated.User.UserId, rotated.User.Username, role, rotated.User.AuthSessionId);
            return OperationResult<AuthTokenResponse>.Success(new AuthTokenResponse
            {
                AccessToken = accessToken,
                RefreshToken = newRefreshToken,
                UserId = rotated.User.UserId,
                Username = rotated.User.Username,
                Role = role,
                Name = rotated.User.Name,
                Email = rotated.User.Email
            });
        }
        catch (StorageValidationException error) { return OperationResult<AuthTokenResponse>.Validation(error.Message); }
    }

    public async Task<OperationResult<AuthSuccessResponseDto>> LogoutAsync(int userId, RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        foreach (var lookup in _refreshTokens.ForLookup(request.RefreshToken))
        {
            var revoked = userId > 0
                ? await _repository.RevokeRefreshTokenAsync(lookup, userId, cancellationToken)
                : await _repository.RevokeRefreshTokenAsync(lookup, cancellationToken);
            if (revoked)
                break;
        }
        return Success("Logged out successfully");
    }

    private static void NormalizeRegistration(RegisterRequest request)
    {
        // The body is untrusted JSON: a property may be null despite its type.
        request.Username = (request.Username ?? string.Empty).Trim();
        request.Email = (request.Email ?? string.Empty).Trim();
        request.Name = (request.Name ?? string.Empty).Trim();
        request.Surname = (request.Surname ?? string.Empty).Trim();
        request.WorkspaceName = (request.WorkspaceName ?? string.Empty).Trim();
        request.AccountName = string.IsNullOrWhiteSpace(request.AccountName)
            ? request.WorkspaceName
            : request.AccountName.Trim();
    }

    private static string? ValidateRegistration(RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            return "Username, email, and password are required.";
        if (request.Password.Length < 8)
            return "Password must be at least 8 characters.";
        if (string.IsNullOrWhiteSpace(request.AccountName))
            return "Account name is required.";
        return null;
    }

    private static string BuildAccountSlug(string value)
    {
        var normalized = new string(value.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray());
        normalized = string.Join('-', normalized.Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(normalized))
            normalized = $"account-{Guid.NewGuid():N}";
        return normalized[..Math.Min(normalized.Length, 80)];
    }

    private static string ToRole(int roleId) => roleId == 1 ? "admin" : "user";

    private static string BuildDisplayName(string name, string surname, string fallback)
    {
        var displayName = string.Join(' ', new[] { name, surname }.Where(value => !string.IsNullOrWhiteSpace(value))).Trim();
        return string.IsNullOrWhiteSpace(displayName) ? fallback : displayName;
    }

    private static OperationResult<AuthSuccessResponseDto> Success(string message)
    {
        return OperationResult<AuthSuccessResponseDto>.Success(new AuthSuccessResponseDto { Message = message, Success = true });
    }
}
