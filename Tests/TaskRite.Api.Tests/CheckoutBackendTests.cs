using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Checkout;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CheckoutBackendTests
{
    [Fact]
    public void TaxIdentifierProtection_EncryptsWithRandomNonceAndDeterministicLookupHash()
    {
        var service = CreateTaxProtectionService();

        var first = service.Protect("10000000146", "tckn", accountId: 42);
        var second = service.Protect("10000000146", "tckn", accountId: 42);

        Assert.NotEqual(first.Nonce, second.Nonce);
        Assert.NotEqual(first.Ciphertext, second.Ciphertext);
        Assert.Equal(first.LookupHash, second.LookupHash);
        Assert.Equal("v-test", first.EncryptionKeyId);
        Assert.Equal("10000000146", service.DecryptForAuthorizedUse(first, 42));
        Assert.DoesNotContain("10000000146", Convert.ToBase64String(first.Ciphertext), StringComparison.Ordinal);
    }

    [Fact]
    public void TaxIdentifierProtection_RejectsTamperedAuthenticationTag()
    {
        var service = CreateTaxProtectionService();
        var protectedIdentifier = service.Protect("10000000146", "tckn", accountId: 42);
        protectedIdentifier.AuthTag[0] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => service.DecryptForAuthorizedUse(protectedIdentifier, 42));
    }

    [Theory]
    [InlineData("10000000146", "tckn", true)]
    [InlineData("1234567890", "vkn", true)]
    [InlineData("10000000145", "tckn", false)]
    [InlineData("1234567891", "vkn", false)]
    public void TaxIdentifierProtection_ValidatesTcknAndVknChecksums(string value, string type, bool expected)
    {
        var service = CreateTaxProtectionService();

        Assert.Equal(expected, service.Validate(value, type));
    }

    [Fact]
    public async Task QuoteAsync_CalculatesFixedPlanVatFromPersistedCartOnly()
    {
        var repository = new FakeCheckoutRepository
        {
            Cart = new CheckoutCartDto
            {
                Id = Guid.NewGuid(),
                Currency = "TRY",
                Items = new[]
                {
                    new CheckoutCartItemDto { Id = 1, PlanName = "Premium", BillingInterval = "monthly", Quantity = 1, UnitPrice = 799m, Subtotal = 799m, IncludedUsers = 15 }
                }
            }
        };
        var service = new CheckoutService(new FakeCurrentUserService(), repository, new NoopTaxIdentifierProtectionService());

        var result = await service.QuoteAsync();

        Assert.True(result.Succeeded);
        Assert.Equal("TRY", result.Value!.Currency);
        Assert.Equal(799m, result.Value.Subtotal);
        Assert.Equal(0.20m, result.Value.TaxRate);
        Assert.Equal(159.80m, result.Value.TaxTotal);
        Assert.Equal(958.80m, result.Value.GrandTotal);
        Assert.Single(result.Value.Lines);
        Assert.Equal(1, result.Value.Lines.Single().Quantity);
        Assert.Equal(15, result.Value.Lines.Single().IncludedUsers);
    }

    [Theory]
    [InlineData("yearly", 1)]
    [InlineData("monthly", 2)]
    public async Task QuoteAsync_RejectsYearlyAndUnsupportedSeatQuantities(string interval, int quantity)
    {
        var repository = new FakeCheckoutRepository
        {
            Cart = new CheckoutCartDto
            {
                Id = Guid.NewGuid(),
                Currency = "TRY",
                Items = new[] { new CheckoutCartItemDto { Id = 1, PlanName = "Premium", BillingInterval = interval, Quantity = quantity, UnitPrice = 799m } }
            }
        };
        var service = new CheckoutService(new FakeCurrentUserService(), repository, new NoopTaxIdentifierProtectionService());

        var result = await service.QuoteAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
    }

    [Fact]
    public async Task CreateOrderAsync_ReturnsExistingOrderForDuplicateIdempotencyKey()
    {
        var existing = new CheckoutOrderDto { Id = Guid.NewGuid(), OrderNumber = "TR-EXISTING", Status = "pending_payment", Currency = "TRY", GrandTotal = 100m };
        var repository = new FakeCheckoutRepository { ExistingOrder = existing };
        var service = new CheckoutService(new FakeCurrentUserService(), repository, new NoopTaxIdentifierProtectionService());

        var result = await service.CreateOrderAsync(new CreateCheckoutOrderRequestDto { BillingProfileId = 7, ProviderCode = "iyzico", IdempotencyKey = "same-key" }, null);

        Assert.True(result.Succeeded);
        Assert.Same(existing, result.Value);
        Assert.False(repository.CreateOrderCalled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateOrderAsync_AnswersACartOrderedMeanwhile(bool bySameRequest)
    {
        var order = new CheckoutOrderDto { Id = Guid.NewGuid(), OrderNumber = "TR-FIRST" };
        var ready = FakeCheckoutRepository.ReadyForOrder();
        var repository = new FakeCheckoutRepository { Cart = ready.Cart, Provider = ready.Provider, OrderedMeanwhile = true, OrderOfSameRequest = bySameRequest ? order : null };
        var service = new CheckoutService(new FakeCurrentUserService(), repository, new NoopTaxIdentifierProtectionService());

        var result = await service.CreateOrderAsync(new CreateCheckoutOrderRequestDto { BillingProfileId = 7, ProviderCode = "iyzico", IdempotencyKey = "key" }, null);

        Assert.Equal(bySameRequest, result.Succeeded);
        if (bySameRequest)
            Assert.Same(order, result.Value);
        else
            Assert.Equal(OperationErrorType.Conflict, result.ErrorType);
    }

    [Fact]
    public async Task CreateOrderAsync_BlocksUnconfiguredPaymentProviders()
    {
        var repository = FakeCheckoutRepository.ReadyForOrder();
        repository.Provider = new PaymentProviderDto { Code = "iyzico", IsEnabled = true, IsConfigured = false, SupportedCurrencies = new[] { "TRY" } };
        var service = new CheckoutService(new FakeCurrentUserService(), repository, new NoopTaxIdentifierProtectionService());

        var result = await service.CreateOrderAsync(new CreateCheckoutOrderRequestDto { BillingProfileId = 7, ProviderCode = "iyzico", IdempotencyKey = "new-key" }, null);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.False(repository.CreateOrderCalled);
    }

    [Fact]
    public async Task BillingProfileCreate_StoresProtectedTaxIdentifierAndReturnsMaskedValue()
    {
        var repository = new FakeCheckoutRepository();
        var taxProtection = CreateTaxProtectionService();
        var service = new CheckoutService(new FakeCurrentUserService(), repository, taxProtection);

        var result = await service.CreateBillingProfileAsync(new BillingProfileRequestDto
        {
            ProfileName = "Acme",
            BillingType = "business",
            BusinessEntityType = "legal_entity",
            CompanyName = "Acme A.S.",
            TaxNumberType = "vkn",
            TaxNumber = "1234567890",
            Email = "billing@example.com",
            CountryCode = "TR",
            City = "Istanbul",
            AddressLine1 = "Test address"
        });

        Assert.True(result.Succeeded);
        Assert.NotNull(repository.LastProtectedTaxIdentifier);
        Assert.Equal("7890", repository.LastProtectedTaxIdentifier!.Last4);
        Assert.Equal("***7890", result.Value!.TaxNumberMasked);
    }

    private static TaxIdentifierProtectionService CreateTaxProtectionService()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Checkout:TaxIdentifier:EncryptionKeyId"] = "v-test",
            ["Checkout:TaxIdentifier:EncryptionKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()),
            ["Checkout:TaxIdentifier:LookupKey"] = Convert.ToBase64String(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray())
        };
        return new TaxIdentifierProtectionService(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    private sealed class FakeCurrentUserService : ICurrentUserService
    {
        public int UserId { get; init; } = 5;
        public bool IsAuthenticated { get; init; } = true;
    }

    private sealed class NoopTaxIdentifierProtectionService : ITaxIdentifierProtectionService
    {
        public ProtectedTaxIdentifier Protect(string taxNumber, string taxNumberType, int accountId)
            => new(Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), taxNumber[^Math.Min(4, taxNumber.Length)..], taxNumberType, "noop");

        public bool Validate(string taxNumber, string taxNumberType) => true;
    }

    private sealed class FakeCheckoutRepository : ICheckoutRepository
    {
        public CheckoutCartDto? Cart { get; set; }
        public CheckoutOrderDto? ExistingOrder { get; set; }
        public PaymentProviderDto? Provider { get; set; }
        public ProtectedTaxIdentifier? LastProtectedTaxIdentifier { get; private set; }
        public bool CreateOrderCalled { get; private set; }

        public static FakeCheckoutRepository ReadyForOrder()
        {
            return new FakeCheckoutRepository
            {
                Cart = new CheckoutCartDto
                {
                    Id = Guid.NewGuid(),
                    Currency = "TRY",
                    Items = new[] { new CheckoutCartItemDto { Id = 1, PlanName = "Pro", BillingInterval = "monthly", Quantity = 1, UnitPrice = 100m, Subtotal = 100m } }
                },
                Provider = new PaymentProviderDto { Code = "iyzico", IsEnabled = true, IsConfigured = true, SupportedCurrencies = new[] { "TRY" } }
            };
        }

        public bool OrderedMeanwhile { get; init; }
        public CheckoutOrderDto? OrderOfSameRequest { get; init; }

        public Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default) => Task.FromResult<int?>(99);
        public Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(accountId == 99 && userId == 5);
        public Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default) => Task.FromResult("TRY");

        public Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default)
            => Task.FromResult<BillingPlanSummaryDto?>(new BillingPlanSummaryDto
            {
                Id = 1,
                Code = planCode,
                Name = "Pro",
                Currency = currency ?? "TRY",
                PriceMonthlyDecimal = 100m,
                BillingPeriod = "Monthly"
            });

        public Task<CheckoutCartDto?> GetOpenCartAsync(int accountId, CancellationToken cancellationToken = default) => Task.FromResult(Cart);

        public Task<CheckoutCartDto> UpsertCartItemAsync(
            int accountId,
            BillingPlanSummaryDto plan,
            string billingInterval,
            int quantity,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Cart ?? new CheckoutCartDto { Currency = plan.Currency });

        public Task<CheckoutCartDto?> UpdateCartItemAsync(int accountId, long itemId, string? billingInterval, int? quantity, CancellationToken cancellationToken = default)
            => Task.FromResult(Cart);

        public Task<CheckoutCartDto?> DeleteCartItemAsync(int accountId, long itemId, CancellationToken cancellationToken = default) => Task.FromResult(Cart);

        public Task<IReadOnlyCollection<BillingProfileDto>> GetBillingProfilesAsync(int accountId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<BillingProfileDto>>(Array.Empty<BillingProfileDto>());

        public Task<BillingProfileDto?> GetBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default)
            => Task.FromResult<BillingProfileDto?>(new BillingProfileDto
            {
                Id = id,
                ProfileName = "Default",
                BillingType = "business",
                CompanyName = "Acme",
                TaxNumberMasked = "***7890",
                TaxNumberLast4 = "7890",
                Email = "billing@example.com",
                CountryCode = "TR",
                City = "Istanbul",
                AddressLine1 = "Test address"
            });

        public Task<BillingProfileDto> CreateBillingProfileAsync(
            int accountId,
            BillingProfileRequestDto request,
            ProtectedTaxIdentifier? protectedTaxIdentifier,
            CancellationToken cancellationToken = default)
        {
            LastProtectedTaxIdentifier = protectedTaxIdentifier;
            return Task.FromResult(new BillingProfileDto
            {
                Id = 7,
                ProfileName = request.ProfileName,
                BillingType = request.BillingType,
                BusinessEntityType = request.BusinessEntityType,
                CompanyName = request.CompanyName,
                TaxNumberMasked = protectedTaxIdentifier == null ? null : $"***{protectedTaxIdentifier.Last4}",
                TaxNumberLast4 = protectedTaxIdentifier?.Last4,
                Email = request.Email,
                CountryCode = request.CountryCode,
                City = request.City,
                AddressLine1 = request.AddressLine1
            });
        }

        public Task<BillingProfileDto?> UpdateBillingProfileAsync(
            int accountId,
            long id,
            BillingProfileRequestDto request,
            ProtectedTaxIdentifier? protectedTaxIdentifier,
            bool replaceTaxNumber,
            CancellationToken cancellationToken = default)
            => Task.FromResult<BillingProfileDto?>(new BillingProfileDto
            {
                Id = id,
                ProfileName = request.ProfileName,
                Email = request.Email,
                CountryCode = request.CountryCode,
                City = request.City,
                AddressLine1 = request.AddressLine1
            });

        public Task<bool> DeleteBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> SetDefaultBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyCollection<PaymentProviderDto>> GetPaymentProvidersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<PaymentProviderDto>>(Provider == null ? Array.Empty<PaymentProviderDto>() : new[] { Provider });

        public Task<PaymentProviderDto?> GetPaymentProviderAsync(string providerCode, CancellationToken cancellationToken = default) => Task.FromResult(Provider);

        public Task<CheckoutOrderDto?> GetOrderByIdempotencyKeyAsync(int accountId, string idempotencyKey, CancellationToken cancellationToken = default)
            => Task.FromResult(ExistingOrder);

        public Task<CheckoutOrderDto?> CreateOrderAsync(
            int accountId,
            CheckoutCartDto cart,
            CheckoutQuoteDto quote,
            BillingProfileDto billingProfile,
            string providerCode,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            CreateOrderCalled = true;
            if (OrderedMeanwhile)
            {
                ExistingOrder = OrderOfSameRequest;
                return Task.FromResult<CheckoutOrderDto?>(null);
            }
            return Task.FromResult<CheckoutOrderDto?>(new CheckoutOrderDto
            {
                Id = Guid.NewGuid(),
                OrderNumber = "TR-NEW",
                Status = "pending_payment",
                Currency = quote.Currency,
                GrandTotal = quote.GrandTotal
            });
        }
    }
}
