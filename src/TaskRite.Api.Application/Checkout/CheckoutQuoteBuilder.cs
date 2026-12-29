using TaskRite.Api.Application.Checkout.Models;

namespace TaskRite.Api.Application.Checkout;

/// <summary>Prices a cart from its stored plan prices. VAT applies to TRY carts only.</summary>
public static class CheckoutQuoteBuilder
{
    public static CheckoutQuoteDto Build(CheckoutCartDto cart, decimal tryVatRate)
    {
        var taxRate = string.Equals(cart.Currency, "TRY", StringComparison.OrdinalIgnoreCase) ? tryVatRate : 0m;
        var taxLabel = taxRate > 0 ? $"VAT ({taxRate:P0})" : null;
        var lines = cart.Items.Select(item =>
        {
            var subtotal = RoundMoney(item.UnitPrice);
            var taxTotal = RoundMoney(subtotal * taxRate);
            return new CheckoutQuoteLineDto
            {
                Id = item.Id,
                PlanId = item.PlanId,
                PlanCode = item.PlanCode,
                Label = item.PlanName,
                Description = item.Description,
                Quantity = 1,
                UnitPrice = item.UnitPrice,
                Subtotal = subtotal,
                TaxTotal = taxTotal,
                TaxRate = taxRate,
                TaxLabel = taxLabel,
                Total = subtotal + taxTotal,
                IncludedUsers = item.IncludedUsers,
                Features = item.Features
            };
        }).ToArray();

        var subtotal = RoundMoney(lines.Sum(line => line.Subtotal));
        var tax = RoundMoney(lines.Sum(line => line.TaxTotal));
        return new CheckoutQuoteDto
        {
            Currency = cart.Currency,
            Subtotal = subtotal,
            DiscountTotal = 0,
            TaxTotal = tax,
            TaxRate = taxRate,
            TaxLabel = taxLabel,
            GrandTotal = subtotal + tax,
            RenewalText = "Billed monthly after verified payment.",
            Changed = false,
            Lines = lines
        };
    }

    private static decimal RoundMoney(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
