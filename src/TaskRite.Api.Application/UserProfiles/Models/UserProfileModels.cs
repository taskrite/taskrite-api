namespace TaskRite.Api.Application.UserProfiles.Models;

public sealed class UserProfileDto
{
    public string Name { get; set; } = "";
    public string SurName { get; set; } = "";
    public string Mail { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Location { get; set; } = "";
    public string Description { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public string Role { get; set; } = "";
    public string Insert_Date { get; set; } = "";
    public string Department { get; set; } = "";
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }
    public List<UserProfileProductDto> Products { get; set; } = new();
    public double HoursLogged { get; set; }
    public int ResolvedTickets { get; set; }
}

public sealed class UserProfileProductDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ManagerName { get; set; } = "";
}

public sealed class UpdateUserProfileRequest
{
    public string? Name { get; set; }
    public string? SurName { get; set; }
    public string? Description { get; set; }
}

public sealed class UpdateUserProfileResult
{
    public string Name { get; set; } = "";
    public string SurName { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class AvatarUploadRequest
{
    public string? FileName { get; set; }
    public string? MimeType { get; set; }
    public string? Base64Data { get; set; }
}

public sealed class AvatarUploadResult
{
    public string AvatarUrl { get; set; } = "";
}

