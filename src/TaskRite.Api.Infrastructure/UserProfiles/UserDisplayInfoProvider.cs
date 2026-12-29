using Dapper;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.UserProfiles;

/// <summary>The name and avatar other people see for a user.</summary>
public sealed class UserDisplayInfoProvider(IConfiguration configuration) : IUserDisplayInfoProvider
{
    private const string FallbackDisplayName = "User";

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<UserDisplayInfo> GetUserDisplayInfoAsync(int userId)
    {
        await using var connection = _database.CreateConnection();
        var profile = await connection.QueryFirstOrDefaultAsync<UserProfileDto>(
            "SELECT up.Name, up.Surname, up.AvatarUrl, u.Username FROM Users u LEFT JOIN User_Profiles up ON up.User_ID = @UserId WHERE u.ID = @UserId",
            new { UserId = userId });

        var name = profile?.Name ?? string.Empty;
        var surname = profile?.Surname ?? string.Empty;
        var username = profile?.Username ?? string.Empty;
        return new UserDisplayInfo
        {
            UserId = userId,
            Name = name,
            Surname = surname,
            Username = username,
            AvatarUrl = profile?.AvatarUrl,
            DisplayName = BuildDisplayName(name, surname, username)
        };
    }

    /// <summary>Full name, or the username when no name was entered.</summary>
    internal static string BuildDisplayName(string name, string surname, string username)
    {
        var fullName = $"{name.Trim()} {surname.Trim()}".Trim();
        if (fullName.Length > 0)
            return fullName;
        return username.Trim() is { Length: > 0 } trimmedUsername ? trimmedUsername : FallbackDisplayName;
    }
}
