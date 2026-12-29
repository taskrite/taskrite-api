namespace TaskRite.Api.Application.Checkout;

public interface ITaxIdentifierProtectionService
{
    ProtectedTaxIdentifier Protect(string taxNumber, string taxNumberType, int accountId);
    bool Validate(string taxNumber, string taxNumberType);
}
