using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;

namespace TaskRite.Api.Infrastructure.Billing;

/// <summary>An order as the payment callback sees it, with the checks a callback must pass.</summary>
internal sealed class OrderPaymentRow
{
    public Guid Id { get; set; }
    public int AccountId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Currency { get; set; } = "TRY";
    public decimal GrandTotal { get; set; }
    public string ProviderCode { get; set; } = string.Empty;
    public string? ProviderReference { get; set; }
    public int? PlanId { get; set; }
    public string? PlanCode { get; set; }
    public string? PlanName { get; set; }
    public string? BillingInterval { get; set; }

    public bool IsPaid => Status == "paid";
    public string BillingPeriod => string.Equals(BillingInterval, "yearly", StringComparison.OrdinalIgnoreCase) ? "Yearly" : "Monthly";

    /// <summary>
    /// The first reason this callback cannot settle the order, or null. An already paid order passes, because
    /// a repeated callback is answered as a duplicate.
    /// </summary>
    public BillingPaymentCompletionOutcome? FindRejection(BillingPaymentCallbackCommand command)
    {
        if (!string.Equals(ProviderCode, command.Provider, StringComparison.OrdinalIgnoreCase))
            return BillingPaymentCompletionOutcome.ProviderMismatch;
        if (!string.Equals(BillingCurrency.Normalize(Currency), BillingCurrency.Normalize(command.Currency), StringComparison.OrdinalIgnoreCase))
            return BillingPaymentCompletionOutcome.CurrencyMismatch;
        if (RoundMoney(GrandTotal) != RoundMoney(command.Amount))
            return BillingPaymentCompletionOutcome.AmountMismatch;
        if (string.IsNullOrWhiteSpace(PlanCode) || !PlanId.HasValue)
            return BillingPaymentCompletionOutcome.MissingOrderPlan;
        if (IsPaid)
            return null;
        if (Status is not ("pending_payment" or "payment_prepared"))
            return BillingPaymentCompletionOutcome.InvalidState;
        if (!string.IsNullOrWhiteSpace(ProviderReference) && !string.Equals(ProviderReference, command.ProviderReference, StringComparison.Ordinal))
            return BillingPaymentCompletionOutcome.ProviderMismatch;
        return null;
    }

    public BillingPaymentCompletionResult ToResult(BillingPaymentCompletionOutcome outcome) => new()
    {
        Outcome = outcome,
        AccountId = AccountId,
        PlanCode = PlanCode ?? string.Empty,
        PlanName = PlanName ?? string.Empty,
        Amount = GrandTotal,
        Currency = BillingCurrency.Normalize(Currency),
        BillingPeriod = BillingPeriod
    };

    private static decimal RoundMoney(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
