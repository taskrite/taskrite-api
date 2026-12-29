using TaskRite.Api.Application.Checkout.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Checkout;

public interface ICheckoutService
{
    Task<OperationResult<CheckoutCartDto>> GetCartAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<CheckoutCartDto>> AddCartItemAsync(AddCheckoutCartItemRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<CheckoutCartDto>> UpdateCartItemAsync(long itemId, UpdateCheckoutCartItemRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<CheckoutCartDto>> DeleteCartItemAsync(long itemId, CancellationToken cancellationToken = default);
    Task<OperationResult<CheckoutQuoteDto>> QuoteAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<BillingProfileDto>>> GetBillingProfilesAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<BillingProfileDto>> GetBillingProfileAsync(long id, CancellationToken cancellationToken = default);
    Task<OperationResult<BillingProfileDto>> CreateBillingProfileAsync(BillingProfileRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<BillingProfileDto>> UpdateBillingProfileAsync(long id, BillingProfileRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteBillingProfileAsync(long id, CancellationToken cancellationToken = default);
    Task<OperationResult<BillingProfileDto>> SetDefaultBillingProfileAsync(long id, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<PaymentProviderDto>>> GetPaymentProvidersAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<CheckoutOrderDto>> CreateOrderAsync(CreateCheckoutOrderRequestDto request, string? headerIdempotencyKey, CancellationToken cancellationToken = default);
}
