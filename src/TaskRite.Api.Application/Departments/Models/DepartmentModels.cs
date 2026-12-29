namespace TaskRite.Api.Application.Departments.Models;

public sealed class DepartmentRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Email { get; set; }
    public int? CategoryId { get; set; }
    public int SortOrder { get; set; } = 100;
}

public sealed class DepartmentDto
{
    public int id { get; set; }
    public int productId { get; set; }
    public string name { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public string? email { get; set; }
    public int? categoryId { get; set; }
    public string categoryCode { get; set; } = "GENERAL";
    public string categoryName { get; set; } = "General";
    public string dashboardTemplateKey { get; set; } = "general";
    public int sortOrder { get; set; } = 100;
    public DateTime? createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
    public int userCount { get; set; }
    public int? memberCount { get; set; }
    public IReadOnlyCollection<DepartmentMemberPreviewDto> memberPreview { get; set; } = Array.Empty<DepartmentMemberPreviewDto>();
}

public sealed class DepartmentMemberPreviewDto
{
    public int departmentId { get; set; }
    public int userId { get; set; }
    public string userName { get; set; } = string.Empty;
    public string role { get; set; } = "Member";
    public string? avatarUrl { get; set; }
}

public sealed class DepartmentListResult
{
    public IReadOnlyCollection<DepartmentDto> Items { get; set; } = Array.Empty<DepartmentDto>();
    public int Total { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; }
}

public sealed class DepartmentDetailDto
{
    public int id { get; set; }
    public int productId { get; set; }
    public string name { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public string? email { get; set; }
    public int? categoryId { get; set; }
    public string categoryCode { get; set; } = "GENERAL";
    public string categoryName { get; set; } = "General";
    public string dashboardTemplateKey { get; set; } = "general";
    public DateTime? createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
    public List<DepartmentUserDto> users { get; set; } = new();
}

public sealed class DepartmentUserDto
{
    public int id { get; set; }
    public int userId { get; set; }
    public int departmentId { get; set; }
    public string userName { get; set; } = string.Empty;
    public string email { get; set; } = string.Empty;
    public string role { get; set; } = "Member";
    public bool isPrimary { get; set; }
    public string? avatarUrl { get; set; }
    public string? profileImageUrl { get; set; }
    public DateTime? joinDate { get; set; }
}

public sealed class AddUserToDepartmentRequest
{
    public int UserId { get; set; }
    public string? Role { get; set; }
    public bool IsPrimary { get; set; }
}

public sealed class DepartmentCreatedResult
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Email { get; set; }
    public int? CategoryId { get; set; }
    public string CategoryCode { get; set; } = "GENERAL";
    public string CategoryName { get; set; } = "General";
    public int UserCount { get; set; }
}

public sealed class DepartmentCategoryDto
{
    public int id { get; set; }
    public int? productId { get; set; }
    public string code { get; set; } = string.Empty;
    public string name { get; set; } = string.Empty;
    public string description { get; set; } = string.Empty;
    public string dashboardTemplateKey { get; set; } = "general";
    public bool isSystem { get; set; }
    public bool isActive { get; set; }
}

public sealed class DepartmentCategoryRequest
{
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? Description { get; set; }
    public string? DashboardTemplateKey { get; set; }
}

public sealed class DepartmentAuditSnapshot
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Email { get; set; }
    public int CreatedBy { get; set; }
    public string? ManagerDisplayName { get; set; }
    public int MemberCount { get; set; }
    public bool IsDeleted { get; set; }
}

public sealed class DepartmentMemberAuditSnapshot
{
    public int UserId { get; set; }
    public int DepartmentId { get; set; }
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string Role { get; set; } = "Member";
    public DateTime? JoinedDate { get; set; }
}

