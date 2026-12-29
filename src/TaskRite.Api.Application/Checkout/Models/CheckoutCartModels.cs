using TaskRite.Api.Application.Billing.Models;

namespace TaskRite.Api.Application.Checkout.Models;

public sealed class CheckoutCartDto
{
    public Guid? Id { get; set; }
    public string Status { get; set; } = "open";
    public string Currency { get; set; } = "TRY";
    public IReadOnlyCollection<CheckoutCartItemDto> Items { get; set; } = Array.Empty<CheckoutCartItemDto>();
    public DateTime? ExpiresAt { get; set; }
}

public sealed class CheckoutCartItemDto
{
    public long Id { get; set; }
    public int? PlanId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string BillingInterval { get; set; } = "monthly";
    public int Quantity { get; set; } = 1;
    public string Currency { get; set; } = "TRY";
    public decimal UnitPrice { get; set; }
    public decimal Subtotal { get; set; }
    public int? IncludedUsers { get; set; }
    public IReadOnlyCollection<BillingFeatureDto> Features { get; set; } = Array.Empty<BillingFeatureDto>();
}

public sealed class AddCheckoutCartItemRequestDto
{
    public string PlanCode { get; set; } = string.Empty;
    public string? BillingInterval { get; set; }
    public int? Quantity { get; set; }
}

public sealed class UpdateCheckoutCartItemRequestDto
{
    public string? BillingInterval { get; set; }
    public int? Quantity { get; set; }
}

public sealed class CheckoutQuoteDto
{
    public string Currency { get; set; } = "TRY";
    public decimal Subtotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal? TaxRate { get; set; }
    public string? TaxLabel { get; set; }
    public decimal GrandTotal { get; set; }
    public string? RenewalText { get; set; }
    public bool Changed { get; set; }
    public IReadOnlyCollection<CheckoutQuoteLineDto> Lines { get; set; } = Array.Empty<CheckoutQuoteLineDto>();
}

public sealed class CheckoutQuoteLineDto
{
    public long? Id { get; set; }
    public int? PlanId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal? TaxRate { get; set; }
    public string? TaxLabel { get; set; }
    public decimal Total { get; set; }
    public int? IncludedUsers { get; set; }
    public IReadOnlyCollection<BillingFeatureDto> Features { get; set; } = Array.Empty<BillingFeatureDto>();
}
