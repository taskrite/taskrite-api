using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>Access rule of the operations side: a signed-in member of the product whose plan includes customer tickets.</summary>
public sealed class CustomerTicketOperationsAccess
{
    /// <summary>Plan feature that switches customer ticketing on for an account.</summary>
    public const string FeatureKey = "Customer_Ticket";

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly IBillingService _billingService;

    public CustomerTicketOperationsAccess(ICurrentUserService currentUser, IProductAccessService productAccess, IBillingService billingService)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _billingService = billingService;
    }

    public async Task<OperationResult> EnsureProductAccessAsync(int productId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden();
        var feature = await _billingService.CheckProductAccountFeatureAsync(productId, FeatureKey, cancellationToken);
        return feature.IsAllowed ? OperationResult.Success() : OperationResult.Forbidden(feature.Message);
    }
}
