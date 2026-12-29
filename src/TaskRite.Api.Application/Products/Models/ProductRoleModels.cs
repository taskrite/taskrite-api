namespace TaskRite.Api.Application.Products.Models;

public sealed class ProductRoleDto
{
    public int Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool CanManageMembers { get; set; }
    public bool CanAccessDeliveryControl { get; set; }
    public bool CanAccessBilling { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
}

public sealed class ProductRoleListResponseDto
{
    public List<ProductRoleDto> Roles { get; set; } = new();
}
