using System.Globalization;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Checkout.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;

namespace TaskRite.Api.Application.Checkout;

public sealed class CheckoutService : ICheckoutService
{
    private const string Monthly = "monthly";
    private const string MonthlyOnlyMessage = "Only monthly subscriptions are available right now.";
    private const string FixedQuantityMessage = "Seat quantity changes are not supported for this fixed plan subscription.";
    private const int MaxIdempotencyKeyLength = 120;
    private const decimal DefaultTryVatRate = 0.20m;

    private readonly ICurrentUserService _currentUser;
    private readonly ICheckoutRepository _repository;
    private readonly ITaxIdentifierProtectionService _taxProtection;
    private readonly decimal _tryVatRate;
    private readonly bool _freeSaas;

    public CheckoutService(ICurrentUserService currentUser, ICheckoutRepository repository, ITaxIdentifierProtectionService taxProtection, IConfiguration? configuration = null, IEntitlementService? entitlements = null)
    {
        _currentUser = currentUser;
        _repository = repository;
        _taxProtection = taxProtection;
        configuration ??= new ConfigurationBuilder().Build();
        _tryVatRate = ReadTryVatRate(configuration);
        _freeSaas = entitlements?.Mode == DeploymentMode.SaaS
            || DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<OperationResult<CheckoutCartDto>> GetCartAsync(CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutCartDto>(access);

        var cart = await _repository.GetOpenCartAsync(account.AccountId, cancellationToken);
        return OperationResult<CheckoutCartDto>.Success(cart ?? new CheckoutCartDto { Currency = account.Currency, Items = Array.Empty<CheckoutCartItemDto>() });
    }

    public async Task<OperationResult<CheckoutCartDto>> AddCartItemAsync(AddCheckoutCartItemRequestDto request, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutCartDto>(access);

        var planCode = NormalizeCode(request.PlanCode);
        if (string.IsNullOrWhiteSpace(planCode))
            return OperationResult<CheckoutCartDto>.Validation("Plan code is required.");

        var plan = await _repository.GetPlanByCodeAsync(planCode, account.Currency, cancellationToken);
        if (plan == null)
            return OperationResult<CheckoutCartDto>.NotFound("Plan not found.");

        var interval = NormalizeInterval(request.BillingInterval ?? plan.BillingPeriod);
        if (interval != Monthly)
            return OperationResult<CheckoutCartDto>.Validation(MonthlyOnlyMessage);
        if (request.Quantity.HasValue && request.Quantity.Value != 1)
            return OperationResult<CheckoutCartDto>.Validation(FixedQuantityMessage);

        var cart = await _repository.UpsertCartItemAsync(account.AccountId, plan, Monthly, 1, cancellationToken);
        return OperationResult<CheckoutCartDto>.Success(cart);
    }

    public async Task<OperationResult<CheckoutCartDto>> UpdateCartItemAsync(long itemId, UpdateCheckoutCartItemRequestDto request, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutCartDto>(access);

        var interval = request.BillingInterval == null ? null : NormalizeInterval(request.BillingInterval);
        if (interval != null && interval != Monthly)
            return OperationResult<CheckoutCartDto>.Validation(MonthlyOnlyMessage);
        if (request.Quantity.HasValue && request.Quantity.Value != 1)
            return OperationResult<CheckoutCartDto>.Validation(FixedQuantityMessage);

        var cart = await _repository.UpdateCartItemAsync(account.AccountId, itemId, interval, request.Quantity.HasValue ? 1 : null, cancellationToken);
        return cart == null ? OperationResult<CheckoutCartDto>.NotFound("Cart item not found.") : OperationResult<CheckoutCartDto>.Success(cart);
    }

    public async Task<OperationResult<CheckoutCartDto>> DeleteCartItemAsync(long itemId, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutCartDto>(access);

        var cart = await _repository.DeleteCartItemAsync(account.AccountId, itemId, cancellationToken);
        return cart == null ? OperationResult<CheckoutCartDto>.NotFound("Cart item not found.") : OperationResult<CheckoutCartDto>.Success(cart);
    }

    public async Task<OperationResult<CheckoutQuoteDto>> QuoteAsync(CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutQuoteDto>(access);

        var cart = await _repository.GetOpenCartAsync(account.AccountId, cancellationToken);
        if (cart == null || cart.Items.Count == 0)
            return OperationResult<CheckoutQuoteDto>.Validation("Checkout cart is empty.");

        var cartValidation = ValidateSupportedCart(cart);
        if (cartValidation != null)
            return OperationResult<CheckoutQuoteDto>.Validation(cartValidation);

        var quote = CheckoutQuoteBuilder.Build(cart, _tryVatRate);
        return OperationResult<CheckoutQuoteDto>.Success(quote);
    }

    public async Task<OperationResult<IReadOnlyCollection<BillingProfileDto>>> GetBillingProfilesAsync(CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<IReadOnlyCollection<BillingProfileDto>>(access);
        return OperationResult<IReadOnlyCollection<BillingProfileDto>>.Success(await _repository.GetBillingProfilesAsync(account.AccountId, cancellationToken));
    }

    public async Task<OperationResult<BillingProfileDto>> GetBillingProfileAsync(long id, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<BillingProfileDto>(access);
        var profile = await _repository.GetBillingProfileAsync(account.AccountId, id, cancellationToken);
        return profile == null ? OperationResult<BillingProfileDto>.NotFound("Billing profile not found.") : OperationResult<BillingProfileDto>.Success(profile);
    }

    public async Task<OperationResult<BillingProfileDto>> CreateBillingProfileAsync(BillingProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<BillingProfileDto>(access);

        var validation = BillingProfileValidator.Validate(request, requireTaxNumberForLegalEntity: true);
        if (validation != null)
            return OperationResult<BillingProfileDto>.Validation(validation);

        var protectedTax = ProtectIfProvided(request, account.AccountId);
        var profile = await _repository.CreateBillingProfileAsync(account.AccountId, request, protectedTax, cancellationToken);
        return OperationResult<BillingProfileDto>.Success(profile);
    }

    public async Task<OperationResult<BillingProfileDto>> UpdateBillingProfileAsync(long id, BillingProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<BillingProfileDto>(access);

        var existing = await _repository.GetBillingProfileAsync(account.AccountId, id, cancellationToken);
        if (existing == null)
            return OperationResult<BillingProfileDto>.NotFound("Billing profile not found.");

        var replaceTaxNumber = request.ReplaceTaxNumber == true && !string.IsNullOrWhiteSpace(request.TaxNumber);
        var validation = BillingProfileValidator.Validate(request, requireTaxNumberForLegalEntity: existing.TaxNumberMasked == null && replaceTaxNumber);
        if (validation != null)
            return OperationResult<BillingProfileDto>.Validation(validation);

        var protectedTax = replaceTaxNumber ? ProtectIfProvided(request, account.AccountId) : null;
        var profile = await _repository.UpdateBillingProfileAsync(account.AccountId, id, request, protectedTax, replaceTaxNumber, cancellationToken);
        return profile == null ? OperationResult<BillingProfileDto>.NotFound("Billing profile not found.") : OperationResult<BillingProfileDto>.Success(profile);
    }

    public async Task<OperationResult> DeleteBillingProfileAsync(long id, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied(access);
        return await _repository.DeleteBillingProfileAsync(account.AccountId, id, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.NotFound("Billing profile not found.");
    }

    public async Task<OperationResult<BillingProfileDto>> SetDefaultBillingProfileAsync(long id, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<BillingProfileDto>(access);
        var updated = await _repository.SetDefaultBillingProfileAsync(account.AccountId, id, cancellationToken);
        if (!updated)
            return OperationResult<BillingProfileDto>.NotFound("Billing profile not found.");
        var profile = await _repository.GetBillingProfileAsync(account.AccountId, id, cancellationToken);
        return profile == null ? OperationResult<BillingProfileDto>.NotFound("Billing profile not found.") : OperationResult<BillingProfileDto>.Success(profile);
    }

    public async Task<OperationResult<IReadOnlyCollection<PaymentProviderDto>>> GetPaymentProvidersAsync(CancellationToken cancellationToken = default)
    {
        if (_freeSaas)
            return OperationResult<IReadOnlyCollection<PaymentProviderDto>>.Forbidden(FreeSaasReleasePolicy.DisabledMessage);
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<PaymentProviderDto>>.Unauthorized("Invalid token");
        return OperationResult<IReadOnlyCollection<PaymentProviderDto>>.Success(await _repository.GetPaymentProvidersAsync(cancellationToken));
    }

    public async Task<OperationResult<CheckoutOrderDto>> CreateOrderAsync(CreateCheckoutOrderRequestDto request, string? headerIdempotencyKey, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeBillingAsync(cancellationToken);
        if (access.Value is not { } account)
            return Denied<CheckoutOrderDto>(access);

        var idempotencyKey = string.IsNullOrWhiteSpace(headerIdempotencyKey) ? request.IdempotencyKey : headerIdempotencyKey;
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return OperationResult<CheckoutOrderDto>.Validation("Idempotency key is required.");
        idempotencyKey = idempotencyKey.Trim();
        if (idempotencyKey.Length > MaxIdempotencyKeyLength)
            return OperationResult<CheckoutOrderDto>.Validation("Idempotency key is too long.");

        var existing = await _repository.GetOrderByIdempotencyKeyAsync(account.AccountId, idempotencyKey, cancellationToken);
        if (existing != null)
            return OperationResult<CheckoutOrderDto>.Success(existing);

        var cart = await _repository.GetOpenCartAsync(account.AccountId, cancellationToken);
        if (cart == null || cart.Items.Count == 0)
            return OperationResult<CheckoutOrderDto>.Validation("Checkout cart is empty.");
        if (request.CartId.HasValue && cart.Id != request.CartId.Value)
            return OperationResult<CheckoutOrderDto>.Conflict("Checkout cart changed. Refresh checkout and try again.");

        var cartValidation = ValidateSupportedCart(cart);
        if (cartValidation != null)
            return OperationResult<CheckoutOrderDto>.Validation(cartValidation);

        var quote = CheckoutQuoteBuilder.Build(cart, _tryVatRate);
        var profile = await _repository.GetBillingProfileAsync(account.AccountId, request.BillingProfileId, cancellationToken);
        if (profile == null)
            return OperationResult<CheckoutOrderDto>.NotFound("Billing profile not found.");
        if (!string.Equals(profile.CountryCode, "TR", StringComparison.OrdinalIgnoreCase))
            return OperationResult<CheckoutOrderDto>.Validation("Only Turkish billing profiles are supported for TRY subscription orders right now.");

        if (string.IsNullOrWhiteSpace(request.ProviderCode))
            return OperationResult<CheckoutOrderDto>.Validation("Payment provider is required.");
        var provider = await _repository.GetPaymentProviderAsync(request.ProviderCode.Trim(), cancellationToken);
        if (provider == null || !provider.IsEnabled || !provider.IsConfigured)
            return OperationResult<CheckoutOrderDto>.Validation("Online payment is not configured yet.");
        if (provider.SupportedCurrencies.Count > 0 && !provider.SupportedCurrencies.Contains(quote.Currency, StringComparer.OrdinalIgnoreCase))
        {
            return OperationResult<CheckoutOrderDto>.Validation("Payment provider does not support this currency.");
        }

        var order = await _repository.CreateOrderAsync(account.AccountId, cart, quote, profile, provider.Code, idempotencyKey, cancellationToken)
            // The same request may have arrived twice and the other one was faster.
            ?? await _repository.GetOrderByIdempotencyKeyAsync(account.AccountId, idempotencyKey, cancellationToken);
        return order == null
            ? OperationResult<CheckoutOrderDto>.Conflict("Checkout cart changed. Refresh checkout and try again.")
            : OperationResult<CheckoutOrderDto>.Success(order);
    }

    /// <summary>
    /// Checkout is open only to the billing owner of an account, and closed in the free SaaS release.
    /// A signed-in user without an account is answered as unauthorized.
    /// </summary>
    private async Task<OperationResult<BillingAccount>> AuthorizeBillingAsync(CancellationToken cancellationToken)
    {
        if (_freeSaas)
            return OperationResult<BillingAccount>.Forbidden(FreeSaasReleasePolicy.DisabledMessage);
        if (!_currentUser.IsAuthenticated)
            return OperationResult<BillingAccount>.Unauthorized("Invalid token");
        var accountId = await _repository.GetAccountIdForUserAsync(_currentUser.UserId, cancellationToken);
        if (!accountId.HasValue)
            return OperationResult<BillingAccount>.Unauthorized("Account subscription not found");
        var currency = await _repository.GetAccountBillingCurrencyAsync(accountId.Value, cancellationToken);
        return await _repository.IsAccountBillingAdminAsync(accountId.Value, _currentUser.UserId, cancellationToken)
            ? OperationResult<BillingAccount>.Success(new BillingAccount(accountId.Value, currency))
            : OperationResult<BillingAccount>.Forbidden("You do not have billing permission for this account.");
    }

    private static OperationResult<T> Denied<T>(OperationResult<BillingAccount> access)
        => access.ErrorType == OperationErrorType.Unauthorized
            ? OperationResult<T>.Unauthorized(access.Message)
            : OperationResult<T>.Forbidden(access.Message);

    private static OperationResult Denied(OperationResult<BillingAccount> access)
        => access.ErrorType == OperationErrorType.Unauthorized
            ? OperationResult.Unauthorized(access.Message)
            : OperationResult.Forbidden(access.Message);

    private static string? ValidateSupportedCart(CheckoutCartDto cart)
    {
        foreach (var item in cart.Items)
        {
            if (!string.Equals(NormalizeInterval(item.BillingInterval), Monthly, StringComparison.OrdinalIgnoreCase))
                return MonthlyOnlyMessage;
            if (item.Quantity != 1)
                return FixedQuantityMessage;
        }

        return null;
    }

    private ProtectedTaxIdentifier? ProtectIfProvided(BillingProfileRequestDto request, int accountId)
    {
        if (string.IsNullOrWhiteSpace(request.TaxNumber))
            return null;
        return _taxProtection.Protect(request.TaxNumber, NormalizeCode(request.TaxNumberType), accountId);
    }

    private static string NormalizeCode(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string NormalizeInterval(string? value)
        => NormalizeCode(value) switch
        {
            "annual" or "yearly" => "yearly",
            _ => Monthly
        };

    private static decimal ReadTryVatRate(IConfiguration configuration)
    {
        var configured = configuration["Checkout:Tax:TryVatRate"] ?? configuration["Billing:Tax:TryVatRate"];
        return decimal.TryParse(configured, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) && rate >= 0m
            ? rate
            : DefaultTryVatRate;
    }

    private sealed record BillingAccount(int AccountId, string Currency);
}
