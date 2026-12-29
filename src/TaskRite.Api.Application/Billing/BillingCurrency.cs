namespace TaskRite.Api.Application.Billing;

public static class BillingCurrency
{
    private const string Default = "TRY";
    // Width of the currency columns.
    private const int MaxLength = 8;

    public static string Normalize(string? currency)
    {
        var normalized = string.IsNullOrWhiteSpace(currency) ? Default : currency.Trim().ToUpperInvariant();
        return normalized.Length > MaxLength ? normalized[..MaxLength] : normalized;
    }
}
