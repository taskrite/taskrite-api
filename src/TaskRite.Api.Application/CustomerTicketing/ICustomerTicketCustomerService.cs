using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>Management of a product's external customers and their portal links.</summary>
public interface ICustomerTicketCustomerService
{
    Task<OperationResult<AccessKeyResponseDto>> CreateCustomerAsync(int productId, CreateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<List<CustomerTicketCustomerDto>>> ListDeskCustomersAsync(int productId, CustomerDeskCustomerQuery query, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketCustomerDto>> UpdateCustomerAsync(int productId, int customerId, UpdateCustomerTicketCustomerRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketCustomerDto>> SetCustomerStatusAsync(int productId, int customerId, SetCustomerTicketCustomerStatusRequest request, CancellationToken cancellationToken = default);
    /// <summary>Issues a new access key. The previous portal link stops working immediately.</summary>
    Task<OperationResult<AccessResponseDto>> RenewPortalLinkAsync(int productId, int customerId, CancellationToken cancellationToken = default);
    Task<OperationResult<SendCustomerPortalLinkEmailResponseDto>> SendPortalLinkEmailAsync(int productId, int customerId, SendCustomerPortalLinkEmailRequest request, CancellationToken cancellationToken = default);
}
