using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Checkout.Models;

namespace TaskRite.Api.Application.Checkout;

public interface ICheckoutRepository
{
    Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default);
    Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default);
    Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default);
    Task<CheckoutCartDto?> GetOpenCartAsync(int accountId, CancellationToken cancellationToken = default);
    Task<CheckoutCartDto> UpsertCartItemAsync(int accountId, BillingPlanSummaryDto plan, string billingInterval, int quantity, CancellationToken cancellationToken = default);
    Task<CheckoutCartDto?> UpdateCartItemAsync(int accountId, long itemId, string? billingInterval, int? quantity, CancellationToken cancellationToken = default);
    Task<CheckoutCartDto?> DeleteCartItemAsync(int accountId, long itemId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<BillingProfileDto>> GetBillingProfilesAsync(int accountId, CancellationToken cancellationToken = default);
    Task<BillingProfileDto?> GetBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default);
    Task<BillingProfileDto> CreateBillingProfileAsync(int accountId, BillingProfileRequestDto request, ProtectedTaxIdentifier? protectedTaxIdentifier, CancellationToken cancellationToken = default);
    Task<BillingProfileDto?> UpdateBillingProfileAsync(int accountId, long id, BillingProfileRequestDto request, ProtectedTaxIdentifier? protectedTaxIdentifier, bool replaceTaxNumber, CancellationToken cancellationToken = default);
    Task<bool> DeleteBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default);
    Task<bool> SetDefaultBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<PaymentProviderDto>> GetPaymentProvidersAsync(CancellationToken cancellationToken = default);
    Task<PaymentProviderDto?> GetPaymentProviderAsync(string providerCode, CancellationToken cancellationToken = default);
    /// <returns>Null when the cart was already ordered.</returns>
    Task<CheckoutOrderDto?> CreateOrderAsync(int accountId, CheckoutCartDto cart, CheckoutQuoteDto quote, BillingProfileDto billingProfile, string providerCode, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<CheckoutOrderDto?> GetOrderByIdempotencyKeyAsync(int accountId, string idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed record ProtectedTaxIdentifier(
    byte[] Ciphertext,
    byte[] Nonce,
    byte[] AuthTag,
    byte[] LookupHash,
    string Last4,
    string TaxNumberType,
    string EncryptionKeyId);
