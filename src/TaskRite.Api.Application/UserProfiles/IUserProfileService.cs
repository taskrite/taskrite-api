using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.UserProfiles.Models;

namespace TaskRite.Api.Application.UserProfiles;

public interface IUserProfileService
{
    Task<OperationResult<UserProfileDto>> GetProfileAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<UpdateUserProfileResult>> UpdateProfileAsync(int productId, UpdateUserProfileRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<AvatarUploadResult>> UploadAvatarAsync(int productId, AvatarUploadRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteAvatarAsync(int productId, CancellationToken cancellationToken = default);
}

