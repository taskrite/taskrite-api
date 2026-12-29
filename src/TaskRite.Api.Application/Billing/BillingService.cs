using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Application.Billing;

public sealed class BillingService : IBillingService
{
    public const string StorageMetricKey = "StorageMb";
    public const string MaxUploadFileMetricKey = "MaxUploadFileMb";

    private readonly ICurrentUserService _currentUser;
    private readonly IEntitlementService _entitlements;
    private readonly IBillingRepository _repository;
    private readonly IConfiguration _configuration;

    public BillingService(ICurrentUserService currentUser, IEntitlementService entitlements, IBillingRepository repository, IConfiguration configuration)
    {
        _currentUser = currentUser;
        _entitlements = entitlements;
        _repository = repository;
        _configuration = configuration;
    }

    public async Task<OperationResult<BillingOverviewDto>> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<BillingOverviewDto>.Unauthorized("Invalid token");
        var accountId = await _repository.GetAccountIdForUserAsync(_currentUser.UserId, cancellationToken);
        if (!accountId.HasValue || !await _repository.IsAccountBillingAdminAsync(accountId.Value, _currentUser.UserId, cancellationToken))
            return OperationResult<BillingOverviewDto>.Forbidden("Only the workspace owner can access billing.");

        if (_entitlements.Mode == DeploymentMode.Enterprise)
        {
            return OperationResult<BillingOverviewDto>.Success(new BillingOverviewDto
            {
                DeploymentType = "Enterprise",
                PlanCode = "enterprise",
                PlanName = "Enterprise",
                SubscriptionStatus = _entitlements.IsEntitlementAvailable ? "active" : "inactive",
                Features = GetEnterpriseFeatures(),
                Usage = await GetEnterpriseUsageAsync(cancellationToken),
                AvailablePlans = await _repository.GetActivePlansAsync(null, cancellationToken)
            });
        }

        var overview = await _repository.GetCurrentOverviewAsync(_currentUser.UserId, cancellationToken);
        return overview == null
            ? OperationResult<BillingOverviewDto>.NotFound("Account subscription not found")
            : OperationResult<BillingOverviewDto>.Success(overview);
    }

    public async Task<OperationResult<AccountEntitlementsResponse>> GetCurrentEntitlementsAsync(CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<AccountEntitlementsResponse>.Unauthorized();

        if (_entitlements.Mode == DeploymentMode.Enterprise)
        {
            var usage = await GetEnterpriseUsageAsync(cancellationToken);
            return OperationResult<AccountEntitlementsResponse>.Success(new AccountEntitlementsResponse(null, "Enterprise", GetEnterpriseFeatures(), usage));
        }

        var overview = await _repository.GetCurrentEntitlementsAsync(_currentUser.UserId, cancellationToken);
        return overview is null
            ? OperationResult<AccountEntitlementsResponse>.NotFound()
            // Explicit projection: no plan prices, invoices, payment history, profiles or checkout details.
            : OperationResult<AccountEntitlementsResponse>.Success(new AccountEntitlementsResponse(overview.AccountId, overview.DeploymentType, overview.Features, overview.Usage));
    }

    public async Task<OperationResult<ChangePlanResultDto>> ChangeCurrentPlanAsync(ChangePlanRequestDto request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<ChangePlanResultDto>.Unauthorized("Invalid token");
        if (_entitlements.Mode == DeploymentMode.Enterprise)
            return OperationResult<ChangePlanResultDto>.Forbidden("Plans cannot be changed on a self-hosted installation.");
        if (FreeSaasReleasePolicy.IsFreeSaas(_entitlements.Mode))
            return OperationResult<ChangePlanResultDto>.Forbidden(FreeSaasReleasePolicy.DisabledMessage);

        var planCode = request.PlanCode.Trim().ToLowerInvariant();
        if (planCode is not ("free" or "premium"))
        {
            return OperationResult<ChangePlanResultDto>.Validation("Invalid plan code.");
        }

        var accountId = await _repository.GetAccountIdForUserAsync(_currentUser.UserId, cancellationToken);
        if (!accountId.HasValue)
            return OperationResult<ChangePlanResultDto>.NotFound("Account subscription not found");

        var canManageBilling = await _repository.IsAccountBillingAdminAsync(accountId.Value, _currentUser.UserId, cancellationToken);
        if (!canManageBilling)
            return OperationResult<ChangePlanResultDto>.Forbidden("You do not have billing permission for this account.");

        var billingCurrency = await _repository.GetAccountBillingCurrencyAsync(accountId.Value, cancellationToken);
        var plan = await _repository.GetPlanByCodeAsync(planCode, billingCurrency, cancellationToken);
        if (plan == null)
            return OperationResult<ChangePlanResultDto>.NotFound("Plan not found.");

        if (plan.PriceMonthlyDecimal > 0)
        {
            return OperationResult<ChangePlanResultDto>.Success(new ChangePlanResultDto
            {
                Status = "payment_required",
                RequiresPayment = true,
                PlanCode = plan.Code,
                PlanName = plan.Name,
                PriceMonthlyDecimal = plan.PriceMonthlyDecimal,
                Currency = plan.Currency,
                BillingPeriod = plan.BillingPeriod,
                CheckoutUrl = BuildCheckoutUrl(accountId.Value, plan, request),
                CallbackUrl = "/api/billing/payment-callback"
            });
        }

        var changed = await _repository.ChangeAccountPlanAsync(accountId.Value, planCode, _currentUser.UserId, cancellationToken);
        if (!changed)
            return OperationResult<ChangePlanResultDto>.NotFound("Plan not found.");

        var overview = await _repository.GetCurrentOverviewAsync(_currentUser.UserId, cancellationToken);
        return overview == null
            ? OperationResult<ChangePlanResultDto>.NotFound("Account subscription not found")
            : OperationResult<ChangePlanResultDto>.Success(new ChangePlanResultDto
            {
                Status = "changed",
                RequiresPayment = false,
                PlanCode = plan.Code,
                PlanName = plan.Name,
                PriceMonthlyDecimal = plan.PriceMonthlyDecimal,
                Currency = plan.Currency,
                BillingPeriod = plan.BillingPeriod,
                Overview = overview
            });
    }

    /// <summary>Compares hashes in constant time, so neither the content nor the length of the secret can be measured.</summary>
    private static bool SecretsMatch(string expected, string? provided)
        => CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided ?? string.Empty)));

    public async Task<OperationResult<ChangePlanResultDto>> CompletePaymentCallbackAsync(BillingPaymentCallbackRequestDto request, CancellationToken cancellationToken = default)
    {
        if (FreeSaasReleasePolicy.IsFreeSaas(_entitlements.Mode))
            return OperationResult<ChangePlanResultDto>.Forbidden(FreeSaasReleasePolicy.DisabledMessage);
        if (!IsLegacyPaymentCallbackEnabled())
        {
            return OperationResult<ChangePlanResultDto>.Forbidden("Legacy payment callback is disabled.");
        }

        var configuredSecret = _configuration["Billing:PaymentCallbackSecret"];
        if (ConfigurationGuard.IsMissingOrPlaceholder(configuredSecret))
        {
            return OperationResult<ChangePlanResultDto>.Forbidden("Payment callback secret is not configured.");
        }

        if (!SecretsMatch(configuredSecret!, request.Secret))
        {
            return OperationResult<ChangePlanResultDto>.Forbidden("Payment callback secret is invalid.");
        }

        if (!string.Equals(request.Status.Trim(), "paid", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult<ChangePlanResultDto>.Validation("Payment was not completed.");
        }

        var validation = ValidatePaymentCallbackShape(request);
        if (validation != null)
            return OperationResult<ChangePlanResultDto>.Validation(validation);

        var command = new BillingPaymentCallbackCommand
        {
            OrderId = request.OrderId,
            OrderNumber = request.OrderNumber?.Trim(),
            Provider = request.Provider!.Trim(),
            ProviderEventId = request.ProviderEventId!.Trim(),
            ProviderReference = request.ProviderReference!.Trim(),
            Amount = decimal.Round(request.Amount!.Value, 2, MidpointRounding.AwayFromZero),
            Currency = BillingCurrency.Normalize(request.Currency)
        };

        var completion = await _repository.CompleteOrderPaymentAsync(command, cancellationToken);
        return ToCallbackResult(completion);
    }

    public async Task<BillingLimitCheck> CheckCurrentAccountLimitAsync(string metricKey, CancellationToken cancellationToken = default)
    {
        if (_entitlements.Mode == DeploymentMode.Enterprise)
            return await CheckEnterpriseLimitAsync(metricKey, cancellationToken);
        var accountId = await _repository.GetAccountIdForUserAsync(_currentUser.UserId, cancellationToken);
        return accountId.HasValue
            ? await CheckAccountLimitAsync(accountId.Value, metricKey, cancellationToken)
            : BillingLimitCheck.Denied(metricKey, 0, 0);
    }

    public async Task<BillingLimitCheck> CheckProductAccountLimitAsync(int productId, string metricKey, CancellationToken cancellationToken = default)
    {
        if (_entitlements.Mode == DeploymentMode.Enterprise)
            return await CheckEnterpriseLimitAsync(metricKey, cancellationToken);
        var accountId = await _repository.GetAccountIdForProductAsync(productId, cancellationToken);
        return accountId.HasValue
            ? await CheckAccountLimitAsync(accountId.Value, metricKey, cancellationToken)
            : BillingLimitCheck.Denied(metricKey, 0, 0);
    }

    public async Task<BillingLimitCheck> CheckProductAccountStorageLimitAsync(int productId, long incomingFileBytes, CancellationToken cancellationToken = default)
    {
        if (_entitlements.Mode == DeploymentMode.Enterprise)
        {
            return BillingLimitCheck.Allowed(StorageMetricKey);
        }

        var accountId = await _repository.GetAccountIdForProductAsync(productId, cancellationToken);
        if (!accountId.HasValue)
        {
            return BillingLimitCheck.Denied(StorageMetricKey, 0, 0, "Account subscription not found.");
        }

        var incomingMb = BytesToCeilingMb(incomingFileBytes);
        var maxFileMb = await _repository.GetPlanLimitAsync(accountId.Value, MaxUploadFileMetricKey, cancellationToken);
        if (maxFileMb.HasValue && incomingMb > maxFileMb.Value)
        {
            return BillingLimitCheck.Denied(
                MaxUploadFileMetricKey,
                incomingMb,
                maxFileMb.Value,
                $"The upload limit for a single file on this plan is {maxFileMb.Value} MB.");
        }

        var storageLimitMb = await _repository.GetPlanLimitAsync(accountId.Value, StorageMetricKey, cancellationToken);
        if (!storageLimitMb.HasValue)
        {
            return BillingLimitCheck.Allowed(StorageMetricKey);
        }

        var usedMb = await _repository.CountUsageAsync(accountId.Value, StorageMetricKey, cancellationToken);
        var projectedUsageMb = usedMb + incomingMb;
        return projectedUsageMb <= storageLimitMb.Value
            ? BillingLimitCheck.Allowed(StorageMetricKey, usedMb, storageLimitMb)
            : BillingLimitCheck.Denied(
                StorageMetricKey,
                projectedUsageMb,
                storageLimitMb.Value,
                $"Storage quota exceeded. Required space: {projectedUsageMb}/{storageLimitMb.Value} MB.");
    }

    public async Task<BillingFeatureCheck> CheckProductAccountFeatureAsync(int productId, string featureKey, CancellationToken cancellationToken = default)
    {
        if (_entitlements.Mode == DeploymentMode.Enterprise)
            return CheckEnterpriseFeature(featureKey);

        var accountId = await _repository.GetAccountIdForProductAsync(productId, cancellationToken);
        return accountId.HasValue
            ? await CheckAccountFeatureAsync(accountId.Value, featureKey, cancellationToken)
            : BillingFeatureCheck.Denied(featureKey, "Account subscription not found.");
    }

    public Task<int?> GetCurrentAccountIdAsync(CancellationToken cancellationToken = default)
    {
        return _entitlements.Mode == DeploymentMode.Enterprise
            ? Task.FromResult<int?>(null)
            : _repository.GetAccountIdForUserAsync(_currentUser.UserId, cancellationToken);
    }

    private BillingFeatureDto[] GetEnterpriseFeatures()
        => _entitlements.GetFeatures().Select(feature => new BillingFeatureDto { FeatureKey = feature, IsEnabled = true }).ToArray();

    private async Task<IReadOnlyCollection<BillingUsageDto>> GetEnterpriseUsageAsync(CancellationToken cancellationToken)
    {
        var usage = new List<BillingUsageDto>();
        foreach (var limit in _entitlements.GetLimits().Where(limit => limit.Value.HasValue))
        {
            usage.Add(new BillingUsageDto
            {
                MetricKey = limit.Key,
                UsedValue = await _repository.CountEnterpriseUsageAsync(limit.Key, cancellationToken),
                LimitValue = limit.Value
            });
        }

        return usage;
    }

    private async Task<BillingLimitCheck> CheckEnterpriseLimitAsync(string metricKey, CancellationToken cancellationToken)
    {
        var limit = _entitlements.GetLimit(metricKey);
        if (!limit.HasValue)
            return BillingLimitCheck.Allowed(metricKey);

        var used = await _repository.CountEnterpriseUsageAsync(metricKey, cancellationToken);
        return used < limit.Value
            ? BillingLimitCheck.Allowed(metricKey, used, limit)
            : BillingLimitCheck.Denied(metricKey, used, limit.Value);
    }

    private async Task<BillingLimitCheck> CheckAccountLimitAsync(int accountId, string metricKey, CancellationToken cancellationToken)
    {
        var limit = await _repository.GetPlanLimitAsync(accountId, metricKey, cancellationToken);
        if (!limit.HasValue)
            return BillingLimitCheck.Allowed(metricKey);

        var used = await _repository.CountUsageAsync(accountId, metricKey, cancellationToken);
        return used < limit.Value
            ? BillingLimitCheck.Allowed(metricKey, used, limit)
            : BillingLimitCheck.Denied(metricKey, used, limit.Value);
    }

    private BillingFeatureCheck CheckEnterpriseFeature(string featureKey)
    {
        var entitlement = _entitlements.CheckFeature(featureKey);
        return entitlement.IsAllowed
            ? BillingFeatureCheck.Allowed(featureKey)
            : BillingFeatureCheck.Denied(featureKey, entitlement.Reason);
    }

    private async Task<BillingFeatureCheck> CheckAccountFeatureAsync(int accountId, string featureKey, CancellationToken cancellationToken)
    {
        return await _repository.IsPlanFeatureEnabledAsync(accountId, featureKey, cancellationToken)
            ? BillingFeatureCheck.Allowed(featureKey)
            : BillingFeatureCheck.Denied(featureKey);
    }

    private static int BytesToCeilingMb(long bytes)
    {
        if (bytes <= 0)
            return 0;
        return (int)Math.Ceiling(bytes / 1024d / 1024d);
    }

    private string? BuildCheckoutUrl(int accountId, BillingPlanSummaryDto plan, ChangePlanRequestDto request)
    {
        var configuredCheckoutUrl = _configuration["Billing:CheckoutUrl"];
        if (string.IsNullOrWhiteSpace(configuredCheckoutUrl))
        {
            return null;
        }

        var separator = configuredCheckoutUrl.Contains('?') ? '&' : '?';
        var returnUrl = Uri.EscapeDataString(request.ReturnUrl ?? string.Empty);
        var cancelUrl = Uri.EscapeDataString(request.CancelUrl ?? request.ReturnUrl ?? string.Empty);
        var amount = plan.PriceMonthlyDecimal.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{configuredCheckoutUrl}{separator}accountId={accountId}&planCode={Uri.EscapeDataString(plan.Code)}&amount={amount}&currency={Uri.EscapeDataString(plan.Currency)}&returnUrl={returnUrl}&cancelUrl={cancelUrl}&callback=/api/billing/payment-callback";
    }

    private bool IsLegacyPaymentCallbackEnabled()
    {
        return _configuration.GetValue<bool>("Billing:LegacyPaymentCallback:Enabled");
    }

    private static OperationResult<ChangePlanResultDto> ToCallbackResult(BillingPaymentCompletionResult completion)
        => completion.Outcome switch
        {
            BillingPaymentCompletionOutcome.Applied or BillingPaymentCompletionOutcome.Duplicate => OperationResult<ChangePlanResultDto>.Success(new ChangePlanResultDto
            {
                Status = completion.Outcome == BillingPaymentCompletionOutcome.Duplicate ? "already_processed" : "changed",
                RequiresPayment = false,
                PlanCode = completion.PlanCode,
                PlanName = completion.PlanName,
                PriceMonthlyDecimal = completion.Amount,
                Currency = completion.Currency,
                BillingPeriod = completion.BillingPeriod
            }),
            BillingPaymentCompletionOutcome.UnknownOrder => OperationResult<ChangePlanResultDto>.NotFound("Payment order not found."),
            BillingPaymentCompletionOutcome.ProviderMismatch => OperationResult<ChangePlanResultDto>.Forbidden("Payment provider does not match order."),
            BillingPaymentCompletionOutcome.AmountMismatch => OperationResult<ChangePlanResultDto>.Validation("Payment amount does not match order."),
            BillingPaymentCompletionOutcome.CurrencyMismatch => OperationResult<ChangePlanResultDto>.Validation("Payment currency does not match order."),
            BillingPaymentCompletionOutcome.InvalidState => OperationResult<ChangePlanResultDto>.Conflict("Payment order is not payable."),
            BillingPaymentCompletionOutcome.MissingOrderPlan => OperationResult<ChangePlanResultDto>.Conflict("Payment order is missing plan information."),
            _ => OperationResult<ChangePlanResultDto>.Validation("Payment callback could not be processed.")
        };
    private static string? ValidatePaymentCallbackShape(BillingPaymentCallbackRequestDto request)
    {
        if (!request.OrderId.HasValue && string.IsNullOrWhiteSpace(request.OrderNumber))
            return "Payment callback must reference a server-created order.";
        if (string.IsNullOrWhiteSpace(request.Provider))
            return "Payment provider is required.";
        if (string.IsNullOrWhiteSpace(request.ProviderEventId))
            return "Payment provider event id is required.";
        if (string.IsNullOrWhiteSpace(request.ProviderReference))
            return "Payment provider reference is required.";
        if (!request.Amount.HasValue || request.Amount.Value < 0m)
            return "Payment amount is required.";
        if (string.IsNullOrWhiteSpace(request.Currency))
            return "Payment currency is required.";
        return null;
    }
}
