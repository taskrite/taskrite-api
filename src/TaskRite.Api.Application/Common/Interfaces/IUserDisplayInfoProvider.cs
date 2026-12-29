namespace TaskRite.Api.Application.Common.Interfaces;

/// <summary>Name, username and avatar of a user, as shown next to their activity.</summary>
public sealed class UserDisplayInfo
{
    public int UserId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Surname { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string? AvatarUrl { get; init; }
    public string DisplayName { get; init; } = string.Empty;
}

public interface IUserDisplayInfoProvider
{
    Task<UserDisplayInfo> GetUserDisplayInfoAsync(int userId);
}
