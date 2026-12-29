namespace TaskRite.Api.Infrastructure.Departments;

/// <summary>A department member as read from the database, for the member list and for the preview on the department list.</summary>
internal sealed class DepartmentUserRow
{
    public int ID { get; set; }
    public int DepartmentId { get; set; }
    public int MemberCount { get; set; }
    public int UserId { get; set; }
    public string? Username { get; set; }
    public string? Email { get; set; }
    public string? Role { get; set; }
    public bool IsPrimary { get; set; }
    public DateTime? JoinDate { get; set; }
    public string? Name { get; set; }
    public string? Surname { get; set; }
    public string? AvatarUrl { get; set; }

    public string GetDisplayName()
    {
        var parts = new[] { Name?.Trim(), Surname?.Trim() }.Where(part => !string.IsNullOrEmpty(part));
        var fullName = string.Join(" ", parts);
        return !string.IsNullOrEmpty(fullName) ? fullName : (Username ?? "Unknown");
    }
}
