namespace TaskRite.Api.Application.Billing.Models;

public sealed class BillingOverviewDto
{
    public int? AccountId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string AccountSlug { get; set; } = string.Empty;
    public string DeploymentType { get; set; } = string.Empty;
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string SubscriptionStatus { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public decimal PriceMonthlyDecimal { get; set; }
    public string BillingPeriod { get; set; } = "Monthly";
    public IReadOnlyCollection<BillingFeatureDto> Features { get; set; } = Array.Empty<BillingFeatureDto>();
    public IReadOnlyCollection<BillingUsageDto> Usage { get; set; } = Array.Empty<BillingUsageDto>();
    public IReadOnlyCollection<BillingPlanSummaryDto> AvailablePlans { get; set; } = Array.Empty<BillingPlanSummaryDto>();
    public IReadOnlyCollection<BillingPaymentHistoryDto> PaymentHistory { get; set; } = Array.Empty<BillingPaymentHistoryDto>();
}

public sealed class BillingFeatureDto
{
    public string FeatureKey { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public int? LimitValue { get; set; }
}

public sealed class BillingUsageDto
{
    public string MetricKey { get; set; } = string.Empty;
    public int UsedValue { get; set; }
    public int? LimitValue { get; set; }
    public bool IsUnlimited => !LimitValue.HasValue;
    public bool IsExceeded => LimitValue.HasValue && UsedValue >= LimitValue.Value;
}

public sealed record BillingLimitCheck(bool IsAllowed, string MetricKey, int UsedValue, int? LimitValue, string? Message)
{
    public static BillingLimitCheck Allowed(string metricKey, int usedValue = 0, int? limitValue = null) => new(true, metricKey, usedValue, limitValue, null);
    public static BillingLimitCheck Denied(string metricKey, int usedValue, int limitValue) =>
        new(false, metricKey, usedValue, limitValue, $"Plan limit reached for {metricKey}. Current usage: {usedValue}/{limitValue}.");
    public static BillingLimitCheck Denied(string metricKey, int usedValue, int limitValue, string message) =>
        new(false, metricKey, usedValue, limitValue, message);
}

public sealed record BillingFeatureCheck(bool IsAllowed, string FeatureKey, string? Message)
{
    public static BillingFeatureCheck Allowed(string featureKey) => new(true, featureKey, null);
    public static BillingFeatureCheck Denied(string featureKey, string? message = null) =>
        new(false, featureKey, message ?? $"Current plan does not include {featureKey}.");
}

public sealed class ChangePlanRequestDto
{
    public string PlanCode { get; set; } = string.Empty;
    public string? ReturnUrl { get; set; }
    public string? CancelUrl { get; set; }
}

public sealed class ChangePlanResultDto
{
    public string Status { get; set; } = string.Empty;
    public bool RequiresPayment { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public decimal PriceMonthlyDecimal { get; set; }
    public string BillingPeriod { get; set; } = "Monthly";
    public string Currency { get; set; } = string.Empty;
    public string? CheckoutUrl { get; set; }
    public string? CallbackUrl { get; set; }
    public BillingOverviewDto? Overview { get; set; }
}

public sealed class BillingPlanSummaryDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal PriceMonthlyDecimal { get; set; }
    public string BillingPeriod { get; set; } = "Monthly";
    public string Currency { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class BillingPaymentHistoryDto
{
    public int Id { get; set; }
    public DateTime PaymentDate { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public string BillingPeriod { get; set; } = "Monthly";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? InvoiceId { get; set; }
    public bool InvoiceAvailable { get; set; }
    public string? InvoiceUrl { get; set; }
}

public sealed class BillingPaymentCallbackRequestDto
{
    public Guid? OrderId { get; set; }
    public string? OrderNumber { get; set; }
    public int AccountId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Provider { get; set; }
    public string? ProviderEventId { get; set; }
    public string? ProviderReference { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public string? Secret { get; set; }
}

public sealed class BillingPaymentCallbackCommand
{
    public Guid? OrderId { get; set; }
    public string? OrderNumber { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderEventId { get; set; } = string.Empty;
    public string ProviderReference { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
}

public sealed class BillingPaymentCompletionResult
{
    public BillingPaymentCompletionOutcome Outcome { get; init; }
    public int AccountId { get; init; }
    public string PlanCode { get; init; } = string.Empty;
    public string PlanName { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public string BillingPeriod { get; init; } = "Monthly";
}

public enum BillingPaymentCompletionOutcome
{
    Applied,
    Duplicate,
    UnknownOrder,
    ProviderMismatch,
    AmountMismatch,
    CurrencyMismatch,
    InvalidState,
    MissingOrderPlan
}

