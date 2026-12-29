using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.UserProfiles.Models;

namespace TaskRite.Api.Application.UserProfiles;

public sealed class UserProfileService : IUserProfileService
{
    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/gif",
        "image/webp"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".gif",
        ".webp"
    };

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly IUserProfileRepository _repository;

    public UserProfileService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        IUserProfileRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult<UserProfileDto>> GetProfileAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<UserProfileDto>();

        var profile = await _repository.GetProfileAsync(productId, _currentUser.UserId, cancellationToken);
        return OperationResult<UserProfileDto>.Success(profile);
    }

    public async Task<OperationResult<UpdateUserProfileResult>> UpdateProfileAsync(int productId, UpdateUserProfileRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.SurName))
            {
                return OperationResult<UpdateUserProfileResult>.Validation("Name and surname are required");
            }

            var access = await ValidateProductAccessAsync(productId, cancellationToken);
            if (!access.Succeeded)
                return access.ToFailure<UpdateUserProfileResult>();

            var updated = await _repository.UpdateProfileAsync(_currentUser.UserId, request, cancellationToken);
            if (!updated)
                return OperationResult<UpdateUserProfileResult>.NotFound("User profile not found");

            return OperationResult<UpdateUserProfileResult>.Success(new UpdateUserProfileResult
            {
                Name = request.Name.Trim(),
                SurName = request.SurName.Trim(),
                Description = request.Description ?? ""
            });
        }
        catch (StorageValidationException error) { return OperationResult<UpdateUserProfileResult>.Validation(error.Message); }
    }

    public async Task<OperationResult<AvatarUploadResult>> UploadAvatarAsync(int productId, AvatarUploadRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
            return OperationResult<AvatarUploadResult>.Validation("Request body is required");

        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<AvatarUploadResult>();

        if (string.IsNullOrWhiteSpace(request.FileName))
            return OperationResult<AvatarUploadResult>.Validation("File name is required");
        if (!TryDecodeBase64(request.Base64Data, out var fileBytes))
            return OperationResult<AvatarUploadResult>.Validation("Invalid base64 data");
        if (fileBytes.Length == 0)
            return OperationResult<AvatarUploadResult>.Validation("File is required");
        if (fileBytes.Length > 10 * 1024 * 1024)
            return OperationResult<AvatarUploadResult>.Validation("The file exceeds the 10 MB limit");
        try
        { _ = PrivateImageData.Validate(fileBytes, (request.MimeType ?? "").ToLowerInvariant()); }
        catch (ArgumentException) { return OperationResult<AvatarUploadResult>.Validation("Invalid avatar image signature."); }

        var mimeType = request.MimeType ?? "";
        if (!AllowedMimeTypes.Contains(mimeType))
            return OperationResult<AvatarUploadResult>.Validation("Invalid file type");

        var extension = Path.GetExtension(request.FileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
            return OperationResult<AvatarUploadResult>.Validation("Unsupported file extension");

        var avatarUrl = await _repository.SaveAvatarAsync(_currentUser.UserId, request.FileName, fileBytes, cancellationToken);
        return OperationResult<AvatarUploadResult>.Success(new AvatarUploadResult { AvatarUrl = avatarUrl });
    }

    public async Task<OperationResult> DeleteAvatarAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await ValidateProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access;

        await _repository.DeleteAvatarAsync(_currentUser.UserId, cancellationToken);
        return OperationResult.Success();
    }

    private async Task<OperationResult> ValidateProductAccessAsync(int productId, CancellationToken cancellationToken)
    {
        if (productId <= 0)
            return OperationResult.Validation("Product ID is required");
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized("Invalid token");
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult.Forbidden("You do not have access to this product");

        return OperationResult.Success();
    }


    private static bool TryDecodeBase64(string? input, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var normalized = input.Trim();
        var commaIndex = normalized.IndexOf(',');
        if (normalized.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIndex >= 0)
        {
            normalized = normalized[(commaIndex + 1)..];
        }

        try
        {
            bytes = Convert.FromBase64String(normalized);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
