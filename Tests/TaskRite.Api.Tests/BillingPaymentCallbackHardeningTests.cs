using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class BillingPaymentCallbackHardeningTests
{
    [Fact]
    public async Task CompletePaymentCallbackAsync_IsDisabledByDefault()
    {
        var repository = new FakeBillingRepository();
        var service = CreateService(repository, new Dictionary<string, string?>
        {
            ["Billing:PaymentCallbackSecret"] = "secret"
        });

        var result = await service.CompletePaymentCallbackAsync(ValidCallback());

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Equal(0, repository.CompletePaymentCalls);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("Secret")]
    [InlineData("secret ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task CompletePaymentCallbackAsync_RejectsInvalidSharedSecretBeforeTouchingOrders(string? secret)
    {
        var repository = new FakeBillingRepository();
        var request = ValidCallback();
        request.Secret = secret!;
        var service = CreateService(repository, EnabledConfiguration());

        var result = await service.CompletePaymentCallbackAsync(request);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Equal(0, repository.CompletePaymentCalls);
    }

    [Fact]
    public async Task CompletePaymentCallbackAsync_RequiresServerCreatedOrderReference()
    {
        var repository = new FakeBillingRepository();
        var request = ValidCallback();
        request.OrderId = null;
        request.OrderNumber = " ";
        var service = CreateService(repository, EnabledConfiguration());

        var result = await service.CompletePaymentCallbackAsync(request);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Equal(0, repository.CompletePaymentCalls);
    }

    [Fact]
    public async Task CompletePaymentCallbackAsync_IgnoresCallbackAccountAndPlanAndUsesStoredOrderResult()
    {
        var orderId = Guid.NewGuid();
        var repository = new FakeBillingRepository
        {
            CompletionResult = new BillingPaymentCompletionResult
            {
                Outcome = BillingPaymentCompletionOutcome.Applied,
                AccountId = 42,
                PlanCode = "premium",
                PlanName = "Premium",
                Amount = 799m,
                Currency = "TRY",
                BillingPeriod = "Monthly"
            }
        };
        var service = CreateService(repository, EnabledConfiguration());

        var result = await service.CompletePaymentCallbackAsync(new BillingPaymentCallbackRequestDto
        {
            OrderId = orderId,
            AccountId = 999999,
            PlanCode = "enterprise",
            Status = "paid",
            Provider = "iyzico",
            ProviderEventId = "evt-1",
            ProviderReference = "pay-1",
            Amount = 799m,
            Currency = "try",
            Secret = "secret"
        });

        Assert.True(result.Succeeded);
        Assert.Equal("changed", result.Value!.Status);
        Assert.Equal("premium", result.Value.PlanCode);
        Assert.Equal(799m, result.Value.PriceMonthlyDecimal);
        Assert.Equal("TRY", result.Value.Currency);
        Assert.Equal(orderId, repository.LastCommand!.OrderId);
        Assert.Equal("iyzico", repository.LastCommand.Provider);
        Assert.Equal("evt-1", repository.LastCommand.ProviderEventId);
        Assert.Equal("pay-1", repository.LastCommand.ProviderReference);
        Assert.Equal(799m, repository.LastCommand.Amount);
        Assert.Equal("TRY", repository.LastCommand.Currency);
    }

    [Theory]
    [InlineData(BillingPaymentCompletionOutcome.UnknownOrder, OperationErrorType.NotFound)]
    [InlineData(BillingPaymentCompletionOutcome.ProviderMismatch, OperationErrorType.Forbidden)]
    [InlineData(BillingPaymentCompletionOutcome.AmountMismatch, OperationErrorType.Validation)]
    [InlineData(BillingPaymentCompletionOutcome.CurrencyMismatch, OperationErrorType.Validation)]
    [InlineData(BillingPaymentCompletionOutcome.InvalidState, OperationErrorType.Conflict)]
    [InlineData(BillingPaymentCompletionOutcome.MissingOrderPlan, OperationErrorType.Conflict)]
    public async Task CompletePaymentCallbackAsync_MapsRepositoryRejections(BillingPaymentCompletionOutcome outcome, OperationErrorType errorType)
    {
        var repository = new FakeBillingRepository
        {
            CompletionResult = new BillingPaymentCompletionResult { Outcome = outcome }
        };
        var service = CreateService(repository, EnabledConfiguration());

        var result = await service.CompletePaymentCallbackAsync(ValidCallback());

        Assert.False(result.Succeeded);
        Assert.Equal(errorType, result.ErrorType);
        Assert.Equal(1, repository.CompletePaymentCalls);
    }

    [Fact]
    public async Task CompletePaymentCallbackAsync_TreatsDuplicateProviderEventAsAlreadyProcessedSuccess()
    {
        var repository = new FakeBillingRepository
        {
            CompletionResult = new BillingPaymentCompletionResult
            {
                Outcome = BillingPaymentCompletionOutcome.Duplicate,
                PlanCode = "premium",
                PlanName = "Premium",
                Amount = 799m,
                Currency = "TRY",
                BillingPeriod = "Monthly"
            }
        };
        var service = CreateService(repository, EnabledConfiguration());

        var result = await service.CompletePaymentCallbackAsync(ValidCallback());

        Assert.True(result.Succeeded);
        Assert.Equal("already_processed", result.Value!.Status);
        Assert.Equal(1, repository.CompletePaymentCalls);
    }

    private static BillingPaymentCallbackRequestDto ValidCallback() => new()
    {
        OrderId = Guid.NewGuid(),
        Status = "paid",
        Provider = "iyzico",
        ProviderEventId = "evt-1",
        ProviderReference = "pay-1",
        Amount = 799m,
        Currency = "TRY",
        Secret = "secret"
    };

    private static Dictionary<string, string?> EnabledConfiguration() => new()
    {
        ["Billing:LegacyPaymentCallback:Enabled"] = "true",
        ["Billing:PaymentCallbackSecret"] = "secret"
    };

    private static BillingService CreateService(FakeBillingRepository repository, Dictionary<string, string?> settings)
    {
        return new BillingService(
            new FakeCurrentUserService(),
            new FakeEntitlementService(),
            repository,
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    private sealed class FakeCurrentUserService : ICurrentUserService
    {
        public int UserId => 5;
        public bool IsAuthenticated => true;
    }

    private sealed class FakeEntitlementService : IEntitlementService
    {
        // Legacy callback contract regression for existing licensed installations.
        // SaaS release denial is verified separately in FreeSaasReleaseTests.
        public DeploymentMode Mode => DeploymentMode.Enterprise;
        public bool IsEntitlementAvailable => true;
        public IReadOnlyCollection<string> GetFeatures() => Array.Empty<string>();
        public IReadOnlyDictionary<string, int?> GetLimits() => new Dictionary<string, int?>();
        public int? GetLimit(string metricKey) => null;
        public bool HasFeature(string feature) => false;
        public EntitlementCheckResult CheckFeature(string? feature) => EntitlementCheckResult.Allowed();
    }

    private sealed class FakeBillingRepository : IBillingRepository
    {
        public int CompletePaymentCalls { get; private set; }
        public BillingPaymentCallbackCommand? LastCommand { get; private set; }

        public BillingPaymentCompletionResult CompletionResult { get; set; } = new()
        {
            Outcome = BillingPaymentCompletionOutcome.Applied,
            PlanCode = "premium",
            PlanName = "Premium",
            Amount = 799m,
            Currency = "TRY",
            BillingPeriod = "Monthly"
        };

        public Task<BillingPaymentCompletionResult> CompleteOrderPaymentAsync(BillingPaymentCallbackCommand command, CancellationToken cancellationToken = default)
        {
            CompletePaymentCalls++;
            LastCommand = command;
            return Task.FromResult(CompletionResult);
        }

        public Task<BillingOverviewDto?> GetCurrentOverviewAsync(int userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int?> GetAccountIdForProductAsync(int productId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IReadOnlyCollection<BillingPlanSummaryDto>> GetActivePlansAsync(string? currency = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int?> GetPlanLimitAsync(int accountId, string metricKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> IsPlanFeatureEnabledAsync(int accountId, string featureKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> CountUsageAsync(int accountId, string metricKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> CountEnterpriseUsageAsync(string metricKey, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<bool> ChangeAccountPlanAsync(int accountId, string planCode, int changedByUserId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }
}
