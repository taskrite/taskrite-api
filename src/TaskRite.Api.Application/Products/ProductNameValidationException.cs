namespace TaskRite.Api.Application.Products;

public sealed class ProductNameValidationException : Exception
{
    public ProductNameValidationException(string message) : base(message) { }
}
