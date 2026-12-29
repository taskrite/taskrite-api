namespace TaskRite.Api.Application.ProductUserManagement.Models;

public sealed class UpdateProductUserRequest
{
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public string? RoleName { get; set; }
}

public sealed class UserUpdateResponseDto
{
    public string message { get; set; } = string.Empty;
    public int userId { get; set; }
    public int productId { get; set; }
}

public sealed class ProductUserPermissionsDto
{
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public bool CanDeleteTasks { get; set; }
    public bool CanManageSprints { get; set; }
    public bool CanEditOtherTasks { get; set; }
    public bool CanAccessDeliveryControl { get; set; }
    public bool CanAssignSupportTickets { get; set; }
}

public sealed class UpdateProductUserPermissionsRequest
{
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public bool CanDeleteTasks { get; set; }
    public bool CanManageSprints { get; set; }
    public bool CanEditOtherTasks { get; set; }
    public bool CanAccessDeliveryControl { get; set; }
    public bool CanAssignSupportTickets { get; set; }
}

