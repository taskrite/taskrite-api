using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Infrastructure.Billing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class OrderPaymentRowTests
{
    private static OrderPaymentRow Order(string status = "pending_payment", string? reference = null, int? planId = 3) => new()
    {
        AccountId = 9,
        Status = status,
        Currency = "try",
        GrandTotal = 120.004m,
        ProviderCode = "iyzico",
        ProviderReference = reference,
        PlanId = planId,
        PlanCode = "premium",
        PlanName = "Premium",
        BillingInterval = "yearly"
    };

    private static BillingPaymentCallbackCommand Callback(string provider = "IYZICO", string currency = "TRY", decimal amount = 120m, string reference = "ref-1")
        => new() { Provider = provider, ProviderEventId = "event-1", ProviderReference = reference, Currency = currency, Amount = amount };

    [Theory]
    [InlineData("pending_payment")]
    [InlineData("payment_prepared")]
    [InlineData("paid")]
    public void Matching_callback_is_accepted(string status) => Assert.Null(Order(status).FindRejection(Callback()));

    [Fact]
    public void Mismatches_are_reported_in_provider_currency_amount_plan_order()
    {
        var order = Order(planId: null);
        Assert.Equal(BillingPaymentCompletionOutcome.ProviderMismatch, order.FindRejection(Callback("other", "USD", 1m)));
        Assert.Equal(BillingPaymentCompletionOutcome.CurrencyMismatch, order.FindRejection(Callback(currency: "USD", amount: 1m)));
        Assert.Equal(BillingPaymentCompletionOutcome.AmountMismatch, order.FindRejection(Callback(amount: 120.01m)));
        Assert.Equal(BillingPaymentCompletionOutcome.MissingOrderPlan, order.FindRejection(Callback()));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("Paid")]
    public void Other_states_are_not_payable(string status)
        => Assert.Equal(BillingPaymentCompletionOutcome.InvalidState, Order(status, "ref-other").FindRejection(Callback()));

    [Fact]
    public void Stored_provider_reference_must_match_exactly_unless_already_paid()
    {
        Assert.Equal(BillingPaymentCompletionOutcome.ProviderMismatch, Order(reference: "REF-1").FindRejection(Callback()));
        Assert.Null(Order(reference: "ref-1").FindRejection(Callback()));
        Assert.Null(Order("paid", "REF-1").FindRejection(Callback()));
    }

    [Fact]
    public void Result_describes_the_order_not_the_callback()
    {
        var result = Order().ToResult(BillingPaymentCompletionOutcome.Applied);
        Assert.Equal(BillingPaymentCompletionOutcome.Applied, result.Outcome);
        Assert.Equal((9, "premium", "Premium", 120.004m, "TRY", "Yearly"),
            (result.AccountId, result.PlanCode, result.PlanName, result.Amount, result.Currency, result.BillingPeriod));
    }
}
