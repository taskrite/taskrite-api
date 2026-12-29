namespace TaskRite.Api.Application.Departments.Models;

public class CreateUpdateDepartmentDto
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Email { get; set; }
    public int? CategoryId { get; set; }
    public int SortOrder { get; set; } = 100;
}

public class AddUserToDepartmentDto
{
    public int userId { get; set; }
    public string role { get; set; } = "Member";
    public bool isPrimary { get; set; }
}

public class SetDepartmentMemberRoleDto
{
    public string? role { get; set; }
}

public class CreateDepartmentCategoryDto
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? DashboardTemplateKey { get; set; }
}
