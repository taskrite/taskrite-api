namespace TaskRite.Api.Application.Checkout.Models;

public sealed class BillingProfileDto
{
    public long Id { get; set; }
    public string ProfileName { get; set; } = string.Empty;
    public string BillingType { get; set; } = "individual";
    public string? BusinessEntityType { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? CompanyName { get; set; }
    public string? TaxOffice { get; set; }
    public string? TaxNumberType { get; set; }
    public string? TaxNumberMasked { get; set; }
    public string? TaxNumberLast4 { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string CountryCode { get; set; } = "TR";
    public string City { get; set; } = string.Empty;
    public string? District { get; set; }
    public string AddressLine1 { get; set; } = string.Empty;
    public string? AddressLine2 { get; set; }
    public string? PostalCode { get; set; }
    public bool IsDefault { get; set; }
}

public sealed class BillingProfileRequestDto
{
    public string ProfileName { get; set; } = string.Empty;
    public string BillingType { get; set; } = "individual";
    public string? BusinessEntityType { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? CompanyName { get; set; }
    public string? TaxOffice { get; set; }
    public string? TaxNumberType { get; set; }
    public string? TaxNumber { get; set; }
    public bool? ReplaceTaxNumber { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string CountryCode { get; set; } = "TR";
    public string City { get; set; } = string.Empty;
    public string? District { get; set; }
    public string AddressLine1 { get; set; } = string.Empty;
    public string? AddressLine2 { get; set; }
    public string? PostalCode { get; set; }
    public bool? IsDefault { get; set; }
}

public sealed class PaymentProviderDto
{
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsEnabled { get; set; }
    public bool IsConfigured { get; set; }
    public IReadOnlyCollection<string> SupportedCurrencies { get; set; } = Array.Empty<string>();
    public IReadOnlyCollection<string> SupportedPaymentMethods { get; set; } = Array.Empty<string>();
    public int SortOrder { get; set; }
}

public sealed class CreateCheckoutOrderRequestDto
{
    public Guid? CartId { get; set; }
    public long BillingProfileId { get; set; }
    public string? ProviderCode { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class CheckoutOrderDto
{
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public decimal GrandTotal { get; set; }
}
