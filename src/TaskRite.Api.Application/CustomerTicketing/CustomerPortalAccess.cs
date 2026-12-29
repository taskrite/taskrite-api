using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// Access rule of the customer portal, which has no login: the access key must belong to an active customer and
/// the plan of the product's account must include customer tickets.
/// </summary>
public sealed class CustomerPortalAccess
{
    private readonly ICustomerTicketPortalRepository _repository;
    private readonly IBillingService _billingService;

    public CustomerPortalAccess(ICustomerTicketPortalRepository repository, IBillingService billingService)
    {
        _repository = repository;
        _billingService = billingService;
    }

    /// <summary>Loads only the customer, never the ticket history: every portal write and single read runs through here.</summary>
    public async Task<OperationResult<CustomerTicketCustomerDto>> AuthorizeAsync(string accessKey, CancellationToken cancellationToken)
    {
        var customer = await _repository.GetPortalCustomerAsync(CustomerPortalAccessKey.Hash(accessKey), cancellationToken);
        return customer == null
            ? OperationResult<CustomerTicketCustomerDto>.NotFound("Access key is invalid.")
            : await EnsurePlanAllowsAsync(customer, cancellationToken);
    }

    public async Task<OperationResult<CustomerTicketCustomerDto>> EnsurePlanAllowsAsync(CustomerTicketCustomerDto customer, CancellationToken cancellationToken)
    {
        var feature = await _billingService.CheckProductAccountFeatureAsync(customer.ProductId, CustomerTicketOperationsAccess.FeatureKey, cancellationToken);
        return feature.IsAllowed
            ? OperationResult<CustomerTicketCustomerDto>.Success(customer)
            : OperationResult<CustomerTicketCustomerDto>.Forbidden(feature.Message);
    }
}
