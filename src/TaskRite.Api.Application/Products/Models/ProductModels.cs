namespace TaskRite.Api.Application.Products.Models;

public sealed class ProductSummaryDto
{
    public bool isAccountOwner { get; set; }
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public int managerUserId { get; set; }
    public string Manager_UserName { get; set; } = string.Empty;
    public string? managerName { get; set; }
    public string? managerSurname { get; set; }
    public string? managerAvatarUrl { get; set; }
    public int teamCount { get; set; }
    public bool Status { get; set; }
    public int? accountId { get; set; }
    public string? accountName { get; set; }
    public string? accountSlug { get; set; }
    public string? accountStatus { get; set; }
    public string? deploymentType { get; set; }
    public string? productImageUrl { get; set; }
}

public sealed class TeamMemberDto
{
    public int UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public int RoleId { get; set; }
    public string RoleName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
}

public sealed class ProductUserRoleDto
{
    public int UserId { get; set; }
    public int RoleId { get; set; }
    public string Role { get; set; } = string.Empty;
}

public sealed class ProductUpdateDto
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public int manager_user_id { get; set; }
    public string description { get; set; } = string.Empty;
    public int status { get; set; }
    public string? productImageUrl { get; set; }
}

public sealed class ProductCreateDto
{
    public string name { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public int status { get; set; }
    public string? productImageUrl { get; set; }
}

public sealed class InvitationDto
{
    public string deliveryStatus { get; set; } = "pending";
    public int id { get; set; }
    public int productId { get; set; }
    public int? invitedUserId { get; set; }
    public string invitedUserEmail { get; set; } = string.Empty;
    public string invitedUserName { get; set; } = string.Empty;
    public int invitedByUserId { get; set; }
    public string invitedBy { get; set; } = string.Empty;
    public int status { get; set; }
    public int roleId { get; set; }
    public string roleName { get; set; } = string.Empty;
    public string invitedDate { get; set; } = string.Empty;
    public string? responseDate { get; set; }
    public string productName { get; set; } = string.Empty;
}

public sealed class InvitationCreateDto
{
    public int product_id { get; set; }
    public string invited_email { get; set; } = string.Empty;
    public string invited_user_name { get; set; } = string.Empty;
    public string role_name { get; set; } = string.Empty;
}

public sealed class InvitationCreateResult
{
    public string RoleName { get; set; } = string.Empty;
    public int InvitationId { get; set; }
    public string Token { get; set; } = string.Empty;
}

public sealed class InvitationLookupDto
{
    public int ProductId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string InvitedUserName { get; set; } = string.Empty;
    public string InvitedBy { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string RoleName { get; set; } = string.Empty;
    public bool UserExists { get; set; }
}

public sealed class InvitationSignupDto
{
    public string Token { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Surname { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class ProductUserOptionDto
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
}

public sealed class ProductAuditSnapshot
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int ManagerUserId { get; set; }
    public bool Status { get; set; }
    public int? accountId { get; set; }
    public string? accountName { get; set; }
    public string? accountSlug { get; set; }
    public string? accountStatus { get; set; }
    public string? deploymentType { get; set; }
    public string? ProductImageUrl { get; set; }
}

public sealed class InvitationProcessInfo
{
    public int ProductId { get; set; }
    public int? InvitedUserId { get; set; }
    public string InvitedEmail { get; set; } = string.Empty;
    public int Status { get; set; }
    public int RoleId { get; set; }
    public string RoleName { get; set; } = string.Empty;
}

public sealed class InvitationCancelInfo
{
    public int Status { get; set; }
    public int InvitedByUserId { get; set; }
    public int ProductId { get; set; }
}
public sealed class ProductListResponseDto
{
    public List<ProductSummaryDto> products { get; set; } = new();
    public int total { get; set; }
    public int page { get; set; } = 1;
    public int pageSize { get; set; }
}

public sealed class TeamMembersResponseDto
{
    public List<TeamMemberDto> members { get; set; } = new();
}

public sealed class ProductUpdateRespDto
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public int managerUserId { get; set; }
    public int status { get; set; }
    public string? productImageUrl { get; set; }
}

public sealed class ProductUpdateResponseDto
{
    public string message { get; set; } = string.Empty;
    public ProductUpdateRespDto product { get; set; } = new();
}

public sealed class ProductCreatedResponseDto
{
    public string message { get; set; } = string.Empty;
    public ProductCreatedDto product { get; set; } = new();
}

public sealed class ProductCreatedDto
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public int manager_user_id { get; set; }
    public int owner_user_id { get; set; }
    public int status { get; set; }
    public string? productImageUrl { get; set; }
}

public sealed class ProductDeleteResponseDto
{
    public string message { get; set; } = string.Empty;
    public int productId { get; set; }
}

public sealed class InvitationCreatedDto
{
    public int id { get; set; }
    public int productId { get; set; }
    public string invitedEmail { get; set; } = string.Empty;
    public string status { get; set; } = string.Empty;
}

public sealed class InvitationResponseDto
{
    public string deliveryStatus { get; set; } = "pending";
    public string message { get; set; } = string.Empty;
    public InvitationCreatedDto invitation { get; set; } = new();
}

public sealed class InvitationListResponseDto
{
    public List<InvitationDto> invitations { get; set; } = new();
}

public sealed class ProductSuccessResponseDto
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}







