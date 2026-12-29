using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Application.Products;

/// <summary>Sends, lists, accepts, rejects and cancels product invitations.</summary>
public sealed class ProductInvitationService : IProductInvitationService
{
    private const string InvalidTokenMessage = "Invalid token";
    private const string RoleDeniedMessage = "Invitation role permission denied or revoked.";
    private const string EmailKind = "invitation";
    private const int PendingStatus = 0;
    private const int MinimumPasswordLength = 8;
    private const int MaxRequestsPerWindow = 10;
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(7);

    private readonly ICurrentUserService _currentUser;
    private readonly IProductInvitationRepository _invitations;
    private readonly IProductRepository _products;
    private readonly IProductMemberRepository _members;
    private readonly IProductNotificationService _notificationService;
    private readonly IAuditLogService _auditLogService;
    private readonly IBillingService _billingService;
    private readonly IConfiguration _configuration;
    private readonly IEmailDeliveryTracker _delivery;
    private readonly IDistributedRateLimiter _rateLimiter;
    private readonly ILogger<ProductInvitationService> _logger;
    private readonly bool _saas;

    public ProductInvitationService(
        ICurrentUserService currentUser,
        IProductInvitationRepository invitations,
        IProductRepository products,
        IProductMemberRepository members,
        IProductNotificationService notificationService,
        IAuditLogService auditLogService,
        IBillingService billingService,
        IConfiguration configuration,
        IEmailDeliveryTracker delivery,
        IDistributedRateLimiter rateLimiter,
        ILogger<ProductInvitationService> logger)
    {
        _currentUser = currentUser;
        _invitations = invitations;
        _products = products;
        _members = members;
        _notificationService = notificationService;
        _auditLogService = auditLogService;
        _billingService = billingService;
        _configuration = configuration;
        _delivery = delivery;
        _rateLimiter = rateLimiter;
        _logger = logger;
        _saas = DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<OperationResult<InvitationListResponseDto>> GetInvitationsAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<InvitationListResponseDto>.Unauthorized(InvalidTokenMessage);
        if (!await _products.IsProductManagerAsync(id, _currentUser.UserId, cancellationToken))
            return OperationResult<InvitationListResponseDto>.Forbidden("Only the product manager can view invitations");

        var invitations = await _invitations.GetInvitationsAsync(id, cancellationToken);
        return OperationResult<InvitationListResponseDto>.Success(new InvitationListResponseDto { invitations = invitations.ToList() });
    }

    public async Task<OperationResult<IReadOnlyCollection<InvitationDto>>> GetMyInvitationsAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<InvitationDto>>.Unauthorized(InvalidTokenMessage);

        return OperationResult<IReadOnlyCollection<InvitationDto>>.Success(await _invitations.GetMyInvitationsAsync(_currentUser.UserId, cancellationToken));
    }

    public async Task<OperationResult<InvitationLookupDto>> GetInvitationByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            return OperationResult<InvitationLookupDto>.Validation("Invitation token is required");

        var invitation = await _invitations.GetInvitationByTokenAsync(token.Trim(), cancellationToken);
        return invitation == null
            ? OperationResult<InvitationLookupDto>.NotFound("Invitation not found or expired")
            : OperationResult<InvitationLookupDto>.Success(invitation);
    }

    public async Task<OperationResult<InvitationResponseDto>> CreateInvitationAsync(InvitationCreateDto dto, CancellationToken cancellationToken = default)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.invited_email))
            return OperationResult<InvitationResponseDto>.Validation("Email is required");
        if (dto.product_id <= 0)
            return OperationResult<InvitationResponseDto>.Validation("Product ID is required");
        if (!_currentUser.IsAuthenticated)
            return OperationResult<InvitationResponseDto>.Unauthorized(InvalidTokenMessage);

        try
        {
            return await SaveAndSendInvitationAsync(dto, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<InvitationResponseDto>.Forbidden(RoleDeniedMessage);
        }
        catch (StorageValidationException error)
        {
            return OperationResult<InvitationResponseDto>.Validation(error.Message);
        }
    }

    private async Task<OperationResult<InvitationResponseDto>> SaveAndSendInvitationAsync(InvitationCreateDto dto, CancellationToken cancellationToken)
    {
        if (!await _products.IsProductManagerAsync(dto.product_id, _currentUser.UserId, cancellationToken))
            return OperationResult<InvitationResponseDto>.Forbidden("You do not have permission to send invitations for this product");
        if (!await _products.ProductExistsAsync(dto.product_id, cancellationToken))
            return OperationResult<InvitationResponseDto>.Validation("Product not found");

        dto.invited_email = dto.invited_email.Trim();
        var productName = await _products.GetProductNameAsync(dto.product_id, cancellationToken) ?? "";
        var invitedUserId = await _invitations.GetUserIdByEmailAsync(dto.invited_email, cancellationToken);

        var admission = await _rateLimiter.ConsumeAsync("product-invitation", new[] { new RateLimitDimension("user", _currentUser.UserId.ToString()) }, MaxRequestsPerWindow, RequestWindow, cancellationToken);
        if (!admission.IsAllowed)
            return OperationResult<InvitationResponseDto>.TooManyRequests("Invitation request limit reached. Retry later.");
        var seats = await CheckSelfHostedSeatLimitAsync(dto.product_id, cancellationToken);
        if (!seats.Succeeded)
            return OperationResult<InvitationResponseDto>.Forbidden(seats.Message);

        var requestedRole = ProductRoles.DefaultMemberRole;
        if (!string.IsNullOrWhiteSpace(dto.role_name) && !ProductRoles.TryNormalize(dto.role_name, out requestedRole))
            return OperationResult<InvitationResponseDto>.Validation("Invalid role.");

        var invitation = await _invitations.CreateInvitationAsync(dto, invitedUserId, _currentUser.UserId, requestedRole, Guid.NewGuid().ToString("N"), DateTime.UtcNow.Add(TokenLifetime), cancellationToken);
        // A pending invitation is sent again with the role it was saved with.
        var roleName = string.IsNullOrWhiteSpace(invitation.RoleName) ? requestedRole : invitation.RoleName;
        var invitedDisplayName = await GetInvitedDisplayNameAsync(dto, invitedUserId, cancellationToken);
        var invitedByDisplayName = await _members.GetUserDisplayNameAsync(_currentUser.UserId, cancellationToken) ?? "TaskRite administrator";

        var attempt = await _delivery.BeginAsync(EmailKind, invitation.InvitationId, cancellationToken);
        if (!attempt.HasValue)
            return OperationResult<InvitationResponseDto>.TooManyRequests("Wait before resending this invitation.");
        if (invitedUserId.HasValue)
            await _notificationService.SendInvitationNotificationAsync(invitedUserId.Value, productName, roleName, cancellationToken);
        try
        {
            await _notificationService.SendInvitationEmailAsync(dto.invited_email, invitedDisplayName, productName, roleName, invitedByDisplayName, BuildInvitationUrl(invitation.Token), cancellationToken, attempt, invitation.InvitationId);
            await _delivery.QueuedAsync(EmailKind, invitation.InvitationId, attempt.Value, CancellationToken.None);
        }
        catch (Exception error)
        {
            await _delivery.FailedAsync(EmailKind, invitation.InvitationId, attempt.Value, CancellationToken.None);
            _logger.LogWarning("Invitation email request failed. InvitationId={InvitationId} FailureType={FailureType}", invitation.InvitationId, FailureCode.Of(error));
        }
        var deliveryStatus = await _delivery.StatusAsync(EmailKind, invitation.InvitationId, CancellationToken.None);

        var auditedName = invitedUserId.HasValue
            ? await _members.GetUserDisplayNameAsync(invitedUserId.Value, cancellationToken)
            : dto.invited_email;
        await _auditLogService.RecordAsync(
            ProductAuditEntries.MemberInvited(dto.product_id, productName, invitation.InvitationId, dto.invited_email, roleName, invitedUserId, auditedName),
            cancellationToken);

        return OperationResult<InvitationResponseDto>.Success(new InvitationResponseDto
        {
            deliveryStatus = deliveryStatus,
            message = DeliveryMessage(deliveryStatus),
            invitation = new InvitationCreatedDto { id = invitation.InvitationId, productId = dto.product_id, invitedEmail = dto.invited_email, status = "pending" }
        });
    }

    public async Task<OperationResult<ProductSuccessResponseDto>> AcceptInvitationByTokenAsync(InvitationSignupDto dto, CancellationToken cancellationToken = default)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Token))
            return OperationResult<ProductSuccessResponseDto>.Validation("Invitation token is required");
        dto.Token = dto.Token.Trim();
        dto.Name = (dto.Name ?? string.Empty).Trim();
        dto.Surname = (dto.Surname ?? string.Empty).Trim();
        dto.Username = (dto.Username ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
            return OperationResult<ProductSuccessResponseDto>.Validation("First name, username, and password are required");
        if (dto.Password.Length < MinimumPasswordLength)
            return OperationResult<ProductSuccessResponseDto>.Validation("Password must be at least 8 characters");

        try
        {
            return await SignUpAndAcceptAsync(dto, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<ProductSuccessResponseDto>.Forbidden(RoleDeniedMessage);
        }
        catch (StorageValidationException error)
        {
            return OperationResult<ProductSuccessResponseDto>.Validation(error.Message);
        }
    }

    private async Task<OperationResult<ProductSuccessResponseDto>> SignUpAndAcceptAsync(InvitationSignupDto dto, CancellationToken cancellationToken)
    {
        const string accountExistsMessage = "This email already has an account. Please sign in to accept the invitation.";
        var invitation = await _invitations.GetInvitationByTokenAsync(dto.Token, cancellationToken);
        if (invitation == null)
            return OperationResult<ProductSuccessResponseDto>.NotFound("Invitation not found or expired");
        if (invitation.UserExists)
            return OperationResult<ProductSuccessResponseDto>.Validation(accountExistsMessage);
        if (await _invitations.GetUserIdByUsernameAsync(dto.Username, cancellationToken) is not null)
            return OperationResult<ProductSuccessResponseDto>.Conflict("This username is already in use.");
        if (await _invitations.GetUserIdByEmailAsync(invitation.Email, cancellationToken) is not null)
            return OperationResult<ProductSuccessResponseDto>.Conflict(accountExistsMessage);
        var seats = await CheckSelfHostedSeatLimitAsync(invitation.ProductId, cancellationToken);
        if (!seats.Succeeded)
            return OperationResult<ProductSuccessResponseDto>.Forbidden(seats.Message);

        int userId;
        try
        {
            userId = await _invitations.CreateInvitedUserAndAcceptInvitationAsync(dto.Token, dto, PasswordHasher.HashPassword(dto.Password), cancellationToken);
        }
        catch (AccountQuotaExceededException error)
        {
            return OperationResult<ProductSuccessResponseDto>.Forbidden(error.Message);
        }
        catch (InvalidOperationException error)
        {
            return OperationResult<ProductSuccessResponseDto>.Conflict(error.Message);
        }
        await _notificationService.SendMemberAddedEmailAsync(invitation.Email, BuildDisplayName(dto.Name, dto.Surname, dto.Username), invitation.ProductName, invitation.RoleName, cancellationToken);
        return Success("Invitation accepted successfully");
    }

    public async Task<OperationResult<ProductSuccessResponseDto>> AcceptInvitationAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ProductSuccessResponseDto>.Unauthorized(InvalidTokenMessage);

        var invitation = await _invitations.GetInvitationProcessInfoAsync(id, cancellationToken);
        if (invitation == null)
            return OperationResult<ProductSuccessResponseDto>.NotFound("Invitation not found");
        if (invitation.InvitedUserId != _currentUser.UserId)
            return OperationResult<ProductSuccessResponseDto>.Forbidden("Only the invited user can accept this invitation");
        if (invitation.Status != PendingStatus)
            return OperationResult<ProductSuccessResponseDto>.Validation("Invitation already processed");
        var seats = await CheckSelfHostedSeatLimitAsync(invitation.ProductId, cancellationToken);
        if (!seats.Succeeded)
            return OperationResult<ProductSuccessResponseDto>.Forbidden(seats.Message);

        var userId = _currentUser.UserId;
        try
        {
            await _invitations.AcceptInvitationAsync(id, invitation.ProductId, userId, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<ProductSuccessResponseDto>.Forbidden(RoleDeniedMessage);
        }
        catch (AccountQuotaExceededException error)
        {
            return OperationResult<ProductSuccessResponseDto>.Forbidden(error.Message);
        }
        catch (InvalidOperationException error)
        {
            return OperationResult<ProductSuccessResponseDto>.Conflict(error.Message);
        }

        var acceptedRole = ProductRoles.NormalizeOrDefault(invitation.RoleName);
        var userName = await _members.GetUserDisplayNameAsync(userId, cancellationToken);
        var productName = await _products.GetProductNameAsync(invitation.ProductId, cancellationToken) ?? "TaskRite product";
        await _auditLogService.RecordAsync(ProductAuditEntries.InvitationAccepted(invitation.ProductId, id, userId, userName, acceptedRole), cancellationToken);
        await _auditLogService.RecordAsync(ProductAuditEntries.InvitedMemberAdded(invitation.ProductId, userId, userName, acceptedRole), cancellationToken);
        await _notificationService.SendMemberAddedEmailAsync(invitation.InvitedEmail, userName ?? invitation.InvitedEmail, productName, acceptedRole, cancellationToken);
        return Success("Invitation accepted successfully");
    }

    public async Task<OperationResult<ProductSuccessResponseDto>> RejectInvitationAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ProductSuccessResponseDto>.Unauthorized(InvalidTokenMessage);

        var invitation = await _invitations.GetInvitationProcessInfoAsync(id, cancellationToken);
        if (invitation == null)
            return OperationResult<ProductSuccessResponseDto>.NotFound("Invitation not found");
        if (invitation.InvitedUserId != _currentUser.UserId)
            return OperationResult<ProductSuccessResponseDto>.Forbidden("Only the invited user can reject this invitation");
        if (invitation.Status != PendingStatus)
            return OperationResult<ProductSuccessResponseDto>.Validation("Invitation already processed");

        if (!await _invitations.RejectInvitationAsync(id, cancellationToken))
            return OperationResult<ProductSuccessResponseDto>.Validation("Invitation already processed");
        var userName = await _members.GetUserDisplayNameAsync(_currentUser.UserId, cancellationToken);
        await _auditLogService.RecordAsync(ProductAuditEntries.InvitationDeclined(invitation.ProductId, id, _currentUser.UserId, userName), cancellationToken);
        return Success("Invitation rejected successfully");
    }

    public async Task<OperationResult<ProductSuccessResponseDto>> CancelInvitationAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ProductSuccessResponseDto>.Unauthorized(InvalidTokenMessage);

        var invitation = await _invitations.GetInvitationCancelInfoAsync(id, cancellationToken);
        if (invitation == null)
            return OperationResult<ProductSuccessResponseDto>.NotFound("Invitation not found");
        var isManager = await _products.IsProductManagerAsync(invitation.ProductId, _currentUser.UserId, cancellationToken);
        if (invitation.InvitedByUserId != _currentUser.UserId && !isManager)
            return OperationResult<ProductSuccessResponseDto>.Forbidden("You do not have permission to cancel this invitation");
        if (invitation.Status != PendingStatus)
            return OperationResult<ProductSuccessResponseDto>.Validation("Only pending invitations can be cancelled");

        if (!await _invitations.CancelInvitationAsync(id, cancellationToken))
            return OperationResult<ProductSuccessResponseDto>.Validation("Only pending invitations can be cancelled");
        await _auditLogService.RecordAsync(ProductAuditEntries.InvitationCancelled(invitation.ProductId, id), cancellationToken);
        return Success("Invitation cancelled successfully");
    }

    /// <summary>In SaaS the repository checks the seat limit inside the accepting transaction, so nothing is checked here.</summary>
    private async Task<OperationResult> CheckSelfHostedSeatLimitAsync(int productId, CancellationToken cancellationToken)
    {
        if (_saas)
            return OperationResult.Success();
        var limit = await _billingService.CheckProductAccountLimitAsync(productId, "MaxUsers", cancellationToken);
        return limit.IsAllowed ? OperationResult.Success() : OperationResult.Forbidden(limit.Message);
    }

    private async Task<string> GetInvitedDisplayNameAsync(InvitationCreateDto dto, int? invitedUserId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(dto.invited_user_name))
            return dto.invited_user_name;
        if (!invitedUserId.HasValue)
            return dto.invited_email;
        return await _members.GetUserDisplayNameAsync(invitedUserId.Value, cancellationToken) ?? dto.invited_email;
    }

    private static string DeliveryMessage(string deliveryStatus) => deliveryStatus switch
    {
        "sent" => "Invitation email sent.",
        "failed" => "Invitation saved, email failed. Retry the same invitation later.",
        _ => "Invitation saved, email queued."
    };

    private static OperationResult<ProductSuccessResponseDto> Success(string message) => OperationResult<ProductSuccessResponseDto>.Success(new ProductSuccessResponseDto { Message = message, Success = true });

    private string BuildInvitationUrl(string token)
    {
        var frontendBaseUrl = FrontendAddress.BaseUrl(_configuration);
        return $"{frontendBaseUrl}/accept-invite?token={Uri.EscapeDataString(token)}";
    }

    private static string BuildDisplayName(string name, string surname, string username)
    {
        var displayName = string.Join(' ', new[] { name, surname }.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
        return string.IsNullOrWhiteSpace(displayName) ? username : displayName;
    }
}
