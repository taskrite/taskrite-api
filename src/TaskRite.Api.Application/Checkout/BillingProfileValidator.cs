using System.Text.RegularExpressions;
using TaskRite.Api.Application.Checkout.Models;

namespace TaskRite.Api.Application.Checkout;

public static class BillingProfileValidator
{
    private static readonly Regex EmailPattern = new("^[^\\s@]+@[^\\s@]+\\.[^\\s@]+$", RegexOptions.Compiled);

    /// <summary>Returns the first problem, or null when the profile can be stored.</summary>
    public static string? Validate(BillingProfileRequestDto request, bool requireTaxNumberForLegalEntity)
    {
        if (string.IsNullOrWhiteSpace(request.ProfileName))
            return "Profile name is required.";
        if (string.IsNullOrWhiteSpace(request.Email) || !EmailPattern.IsMatch(request.Email))
            return "Valid billing email is required.";
        if (string.IsNullOrWhiteSpace(request.CountryCode))
            return "Country is required.";
        if (string.IsNullOrWhiteSpace(request.City))
            return "City is required.";
        if (string.IsNullOrWhiteSpace(request.AddressLine1))
            return "Address is required.";

        var billingType = Normalize(request.BillingType);
        if (billingType is not ("individual" or "business"))
            return "Invalid billing type.";

        var businessEntityType = Normalize(request.BusinessEntityType);
        if (billingType == "individual" && (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName)))
            return "First name and last name are required.";
        if (billingType == "business" && businessEntityType is not ("real_person" or "legal_entity"))
            return "Invalid business entity type.";
        if (billingType == "business" && businessEntityType == "real_person" && (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName) || string.IsNullOrWhiteSpace(request.CompanyName)))
            return "Real person business profile is incomplete.";
        if (billingType == "business" && businessEntityType == "legal_entity" && string.IsNullOrWhiteSpace(request.CompanyName))
            return "Company name is required.";
        if (billingType == "business" && businessEntityType == "legal_entity" && requireTaxNumberForLegalEntity && string.IsNullOrWhiteSpace(request.TaxNumber))
            return "Tax identifier is required.";
        return null;
    }

    private static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();
}
