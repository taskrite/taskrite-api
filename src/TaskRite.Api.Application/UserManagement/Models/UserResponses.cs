
namespace TaskRite.Api.Application.UserManagement.Models;

public class DepartmentsDataResponseDto<T>
{
    public T? departments { get; set; }
    public int total { get; set; }
    public int page { get; set; } = 1;
    public int pageSize { get; set; }
}

public class UserDataResponseDto<T>
{
    public T? users { get; set; }
}

public class UserDepartmentDto
{
    public int? departmentId { get; set; }
    public string? department { get; set; }
    public string? role { get; set; }
    public bool found { get; set; }
}

public class UpdateProfileResponseDto
{
    public string Message { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SurName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public class UserProfileDto
{
    public string? Name { get; set; }
    public string? Surname { get; set; }
    public string? Username { get; set; }
    public string? AvatarUrl { get; set; }
}
