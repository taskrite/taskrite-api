using TaskRite.Api.Application.UserProfiles.Models;

namespace TaskRite.Api.Application.UserProfiles;

public interface IUserProfileRepository
{
    Task<UserProfileDto> GetProfileAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> UpdateProfileAsync(int userId, UpdateUserProfileRequest request, CancellationToken cancellationToken = default);
    Task<string> SaveAvatarAsync(int userId, string originalFileName, byte[] fileBytes, CancellationToken cancellationToken = default);
    Task DeleteAvatarAsync(int userId, CancellationToken cancellationToken = default);
}

