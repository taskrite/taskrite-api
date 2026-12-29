namespace TaskRite.Api.Application.UserProfiles.Models;

/// <summary>Request body of the profile update endpoint.</summary>
public class UpdateUserProfileDto
{
    public string Name { get; set; } = "";
    public string SurName { get; set; } = "";
    public string Description { get; set; } = "";
}
