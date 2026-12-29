using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CheckoutRulesTests
{
    private static CheckoutCartDto Cart(string currency, params decimal[] prices) => new()
    {
        Currency = currency,
        Items = prices.Select((price, index) => new CheckoutCartItemDto { Id = index + 1, PlanName = "Plan", UnitPrice = price }).ToArray()
    };

    [Fact]
    public void Quote_rounds_vat_per_line()
    {
        var quote = CheckoutQuoteBuilder.Build(Cart("TRY", 10.03m, 10.03m), 0.20m);
        Assert.Equal(20.06m, quote.Subtotal);
        Assert.Equal(4.02m, quote.TaxTotal);
        Assert.Equal(24.08m, quote.GrandTotal);
    }

    [Fact]
    public void Quote_adds_no_vat_to_other_currencies()
    {
        var quote = CheckoutQuoteBuilder.Build(Cart("USD", 10m), 0.20m);
        Assert.Equal(0m, quote.TaxTotal);
        Assert.Null(quote.TaxLabel);
        Assert.Equal(10m, quote.GrandTotal);
    }

    private static BillingProfileRequestDto Profile(string billingType, string? entityType = null) => new()
    {
        ProfileName = "Main",
        Email = "billing@example.test",
        CountryCode = "TR",
        City = "Istanbul",
        AddressLine1 = "Street 1",
        BillingType = billingType,
        BusinessEntityType = entityType,
        FirstName = "Synthetic",
        LastName = "Person",
        CompanyName = "Synthetic Ltd"
    };

    [Theory]
    [InlineData("individual", null, null)]
    [InlineData(" Business ", "REAL_PERSON", null)]
    [InlineData("business", "legal_entity", "Tax identifier is required.")]
    [InlineData("business", "other", "Invalid business entity type.")]
    [InlineData("other", null, "Invalid billing type.")]
    public void Profile_rules_depend_on_the_billing_type(string billingType, string? entityType, string? expected)
        => Assert.Equal(expected, BillingProfileValidator.Validate(Profile(billingType, entityType), requireTaxNumberForLegalEntity: true));

    [Fact]
    public void Legal_entity_without_tax_number_is_accepted_when_it_is_not_required()
        => Assert.Null(BillingProfileValidator.Validate(Profile("business", "legal_entity"), requireTaxNumberForLegalEntity: false));

    [Fact]
    public void Profile_email_must_look_like_an_address()
    {
        var profile = Profile("individual");
        profile.Email = "not-an-address";
        Assert.Equal("Valid billing email is required.", BillingProfileValidator.Validate(profile, requireTaxNumberForLegalEntity: false));
    }

    [Theory]
    [InlineData(null, "TRY")]
    [InlineData(" usd ", "USD")]
    [InlineData("abcdefghij", "ABCDEFGH")]
    public void Currency_is_trimmed_upper_cased_and_limited(string? value, string expected)
        => Assert.Equal(expected, BillingCurrency.Normalize(value));
}
