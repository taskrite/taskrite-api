using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

public sealed class CustomerTicketCustomerService : ICustomerTicketCustomerService
{
    private readonly ICurrentUserService _currentUser;
    private readonly CustomerTicketOperationsAccess _access;
    private readonly ICustomerTicketCustomerRepository _customers;
    private readonly CustomerTicketEmailNotifier _emails;
    private readonly string _frontendBaseUrl;

    public CustomerTicketCustomerService(
        ICurrentUserService currentUser,
        CustomerTicketOperationsAccess access,
        ICustomerTicketCustomerRepository customers,
        CustomerTicketEmailNotifier emails,
        IConfiguration configuration)
    {
        _currentUser = currentUser;
        _access = access;
        _customers = customers;
        _emails = emails;
        _frontendBaseUrl = FrontendAddress.BaseUrl(configuration);
    }

    public async Task<OperationResult<AccessKeyResponseDto>> CreateCustomerAsync(int productId, CreateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default)
    {
        var problem = CustomerTicketRules.FindCustomerProblem(request.CompanyName, request.ContactName, request.ContactEmail, request.ContactPhone, request.Notes);
        if (problem != null)
            return OperationResult<AccessKeyResponseDto>.Validation(problem);

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<AccessKeyResponseDto>();

        request.CompanyName = request.CompanyName.Trim();
        request.ContactName = request.ContactName.Trim();
        request.ContactEmail = request.ContactEmail.Trim();
        request.ContactPhone = TrimToNull(request.ContactPhone);
        request.Notes = TrimToNull(request.Notes);

        var accessKey = CustomerPortalAccessKey.Create();
        var customerId = await _customers.CreateCustomerAsync(productId, _currentUser.UserId, request, CustomerPortalAccessKey.Hash(accessKey), cancellationToken);
        return OperationResult<AccessKeyResponseDto>.Success(new AccessKeyResponseDto
        {
            customer = new CustomerMiniDto { id = customerId },
            accessKey = accessKey
        });
    }

    public async Task<OperationResult<List<CustomerTicketCustomerDto>>> ListDeskCustomersAsync(int productId, CustomerDeskCustomerQuery query, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<List<CustomerTicketCustomerDto>>();

        var customers = await _customers.ListDeskCustomersAsync(productId, query ?? new CustomerDeskCustomerQuery(), cancellationToken);
        return OperationResult<List<CustomerTicketCustomerDto>>.Success(customers);
    }

    public async Task<OperationResult<CustomerTicketCustomerDto>> UpdateCustomerAsync(int productId, int customerId, UpdateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
            return OperationResult<CustomerTicketCustomerDto>.Validation("Request body is required.");
        var problem = CustomerTicketRules.FindCustomerProblem(request.CompanyName, request.ContactName, request.ContactEmail, request.ContactPhone, request.Notes);
        if (problem != null)
            return OperationResult<CustomerTicketCustomerDto>.Validation(problem);

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketCustomerDto>();

        request.CompanyName = request.CompanyName.Trim();
        request.ContactName = request.ContactName.Trim();
        request.ContactEmail = request.ContactEmail.Trim();
        request.ContactPhone = TrimToNull(request.ContactPhone);
        request.Notes = TrimToNull(request.Notes);

        var updated = await _customers.UpdateCustomerAsync(productId, customerId, _currentUser.UserId, request, cancellationToken);
        return await ReloadCustomerAsync(productId, customerId, updated, cancellationToken);
    }

    public async Task<OperationResult<CustomerTicketCustomerDto>> SetCustomerStatusAsync(int productId, int customerId, SetCustomerTicketCustomerStatusRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
            return OperationResult<CustomerTicketCustomerDto>.Validation("Request body is required.");
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketCustomerDto>();

        var updated = await _customers.SetCustomerActiveAsync(productId, customerId, _currentUser.UserId, request.IsActive, cancellationToken);
        return await ReloadCustomerAsync(productId, customerId, updated, cancellationToken);
    }

    public async Task<OperationResult<AccessResponseDto>> RenewPortalLinkAsync(int productId, int customerId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<AccessResponseDto>();

        var accessKey = CustomerPortalAccessKey.Create();
        var updated = await _customers.UpdateCustomerAccessKeyAsync(productId, customerId, _currentUser.UserId, CustomerPortalAccessKey.Hash(accessKey), cancellationToken);
        return updated
            ? OperationResult<AccessResponseDto>.Success(new AccessResponseDto { customerId = customerId, accessKey = accessKey })
            : OperationResult<AccessResponseDto>.NotFound("Customer not found.");
    }

    public async Task<OperationResult<SendCustomerPortalLinkEmailResponseDto>> SendPortalLinkEmailAsync(
        int productId,
        int customerId,
        SendCustomerPortalLinkEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.PortalUrl) || !Uri.TryCreate(request.PortalUrl, UriKind.Absolute, out var portalUri))
            return OperationResult<SendCustomerPortalLinkEmailResponseDto>.Validation("PortalUrl is required.");

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<SendCustomerPortalLinkEmailResponseDto>();

        var customer = await _customers.GetCustomerAsync(productId, customerId, cancellationToken);
        if (customer == null)
            return OperationResult<SendCustomerPortalLinkEmailResponseDto>.NotFound("Customer not found.");
        if (string.IsNullOrWhiteSpace(customer.ContactEmail))
            return OperationResult<SendCustomerPortalLinkEmailResponseDto>.Validation("Customer contact email is required.");
        if (!CustomerPortalLink.Opens(portalUri, _frontendBaseUrl, customer.AccessKeyHash))
            return OperationResult<SendCustomerPortalLinkEmailResponseDto>.Validation("PortalUrl must be the current portal link of this customer.");

        await _emails.SendPortalLinkAsync(customer, portalUri.ToString(), cancellationToken);

        return OperationResult<SendCustomerPortalLinkEmailResponseDto>.Success(new SendCustomerPortalLinkEmailResponseDto
        {
            CustomerId = customer.Id,
            ContactEmail = customer.ContactEmail,
            PortalUrl = portalUri.ToString(),
            SentAtUtc = DateTime.UtcNow
        });
    }

    private async Task<OperationResult<CustomerTicketCustomerDto>> ReloadCustomerAsync(int productId, int customerId, bool updated, CancellationToken cancellationToken)
    {
        var customer = updated ? await _customers.GetCustomerAsync(productId, customerId, cancellationToken) : null;
        return customer == null
            ? OperationResult<CustomerTicketCustomerDto>.NotFound("Customer not found.")
            : OperationResult<CustomerTicketCustomerDto>.Success(customer);
    }

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
