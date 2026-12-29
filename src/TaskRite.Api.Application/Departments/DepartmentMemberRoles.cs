namespace TaskRite.Api.Application.Departments;

/// <summary>Roles a member holds inside a department, stored in Department_Users.Role.</summary>
public static class DepartmentMemberRoles
{
    public const string Member = "member";
    public const string Manager = "manager";

    /// <summary>Lower-case role for a known value; empty means member; anything else is not a department role.</summary>
    public static string? Normalize(string? role)
    {
        var value = role?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(value) ? Member : value is Member or Manager ? value : null;
    }
}
