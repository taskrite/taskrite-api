namespace TaskRite.Api.Application.Products;

/// <summary>The requested product manager is not an active member of the product.</summary>
public sealed class ProductManagerNotEligibleException()
    : Exception("The product manager must be an active member of the product.");
