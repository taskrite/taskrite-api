using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Application.UserManagement;

public sealed class UserManagementService : IUserManagementService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IEntitlementService _entitlements;
    private readonly IUserManagementRepository _repository;
    private readonly IUserManagementEmailSender _emailSender;

    public UserManagementService(
        ICurrentUserService currentUser,
        IEntitlementService entitlements,
        IUserManagementRepository repository,
        IUserManagementEmailSender emailSender)
    {
        _currentUser = currentUser;
        _entitlements = entitlements;
        _repository = repository;
        _emailSender = emailSender;
    }

    public async Task<OperationResult<bool>> GetAccessAsync(CancellationToken cancellationToken = default)
        => OperationResult<bool>.Success((await ValidateAccessAsync(cancellationToken)).Succeeded);

    public async Task<OperationResult<UserManagementListResponseDto>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        var access = await ValidateAccessAsync(cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<UserManagementListResponseDto>();

        return OperationResult<UserManagementListResponseDto>.Success(new UserManagementListResponseDto
        {
            Users = (await _repository.GetUsersAsync(_currentUser.UserId, cancellationToken)).ToList()
        });
    }

    public async Task<OperationResult<CreateUserManagementResponseDto>> CreateUserAsync(CreateUserManagementRequestDto request, CancellationToken cancellationToken = default)
    {
        try
        {
            request.Normalize();
            if (!request.IsValid(out var errorMessage))
                return OperationResult<CreateUserManagementResponseDto>.Validation(errorMessage);

            var access = await ValidateAccessAsync(cancellationToken);
            if (!access.Succeeded)
                return access.ToFailure<CreateUserManagementResponseDto>();

            if (await _repository.UsernameExistsAsync(request.Username, cancellationToken))
            {
                return OperationResult<CreateUserManagementResponseDto>.Conflict("This username is already in use.");
            }

            if (await _repository.EmailExistsAsync(request.Mail, null, cancellationToken))
            {
                return OperationResult<CreateUserManagementResponseDto>.Conflict("This email address is already in use.");
            }

            var generatedPassword = GenerateRandomPassword(10);
            var createdUser = await _repository.CreateUserAsync(request, PasswordHasher.HashPassword(generatedPassword), _currentUser.UserId, cancellationToken);

            await _emailSender.SendPasswordEmailAsync(new UserPasswordEmailMessage
            {
                Email = request.Mail,
                Name = request.Name,
                Username = request.Username,
                GeneratedPassword = generatedPassword,
                IsReset = false
            }, cancellationToken);

            return OperationResult<CreateUserManagementResponseDto>.Success(new CreateUserManagementResponseDto
            {
                CreatedUser = createdUser,
                PasswordSentByEmail = true
            });
        }
        catch (RegistrationConflictException) { return OperationResult<CreateUserManagementResponseDto>.Conflict("This username or email address is already in use."); }
        catch (UnauthorizedAccessException) { return OperationResult<CreateUserManagementResponseDto>.Forbidden("Instance permission revoked."); }
        catch (StorageValidationException error) { return OperationResult<CreateUserManagementResponseDto>.Validation(error.Message); }
    }

    public async Task<OperationResult<UpdateUserManagementResponseDto>> UpdateUserAsync(int id, UpdateUserManagementRequestDto request, CancellationToken cancellationToken = default)
    {
        try
        {
            request.Normalize();
            if (!request.IsValid(out var errorMessage))
                return OperationResult<UpdateUserManagementResponseDto>.Validation(errorMessage);

            var access = await ValidateAccessAsync(cancellationToken);
            if (!access.Succeeded)
                return access.ToFailure<UpdateUserManagementResponseDto>();

            if (await _repository.GetUserByIdAsync(id, _currentUser.UserId, cancellationToken) == null)
            {
                return OperationResult<UpdateUserManagementResponseDto>.NotFound("User not found.");
            }

            if (await _repository.EmailExistsAsync(request.Mail, id, cancellationToken))
            {
                return OperationResult<UpdateUserManagementResponseDto>.Conflict("This email address is already in use.");
            }

            await _repository.UpdateUserAsync(id, request, _currentUser.UserId, cancellationToken);
            return OperationResult<UpdateUserManagementResponseDto>.Success(new UpdateUserManagementResponseDto
            {
                updatedUser = await _repository.GetUserByIdAsync(id, _currentUser.UserId, cancellationToken),
                message = "User updated."
            });
        }
        catch (RegistrationConflictException) { return OperationResult<UpdateUserManagementResponseDto>.Conflict("This email address is already in use."); }
        catch (UnauthorizedAccessException) { return OperationResult<UpdateUserManagementResponseDto>.Forbidden("Instance permission revoked."); }
        catch (StorageValidationException error) { return OperationResult<UpdateUserManagementResponseDto>.Validation(error.Message); }
    }

    public async Task<OperationResult<UserManagementSuccessResponseDto>> ResetPasswordAsync(int id, CancellationToken cancellationToken = default)
    {
        try
        {
            var access = await ValidateAccessAsync(cancellationToken);
            if (!access.Succeeded)
                return access.ToFailure<UserManagementSuccessResponseDto>();

            var target = await _repository.GetPasswordResetTargetAsync(id, _currentUser.UserId, cancellationToken);
            if (target == null)
                return OperationResult<UserManagementSuccessResponseDto>.NotFound("User not found.");

            var generatedPassword = GenerateRandomPassword(8);
            var updated = await _repository.UpdatePasswordAsync(id, PasswordHasher.HashPassword(generatedPassword), _currentUser.UserId, cancellationToken);
            if (!updated)
                return OperationResult<UserManagementSuccessResponseDto>.NotFound("User not found.");

            await _emailSender.SendPasswordEmailAsync(new UserPasswordEmailMessage
            {
                Email = target.Mail,
                Name = target.FullName,
                Username = target.Username,
                GeneratedPassword = generatedPassword,
                IsReset = true
            }, cancellationToken);

            return OperationResult<UserManagementSuccessResponseDto>.Success(new UserManagementSuccessResponseDto
            {
                success = true,
                message = "The new password was sent to the user's email address."
            });
        }
        catch (UnauthorizedAccessException) { return OperationResult<UserManagementSuccessResponseDto>.Forbidden("Instance permission revoked."); }
        catch (StorageValidationException error) { return OperationResult<UserManagementSuccessResponseDto>.Validation(error.Message); }
    }

    private async Task<OperationResult> ValidateAccessAsync(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        if (_entitlements.Mode != DeploymentMode.Enterprise)
        {
            return OperationResult.Forbidden("User Management is only available in the Enterprise distribution.");
        }

        return await _repository.CanManageInstanceUsersAsync(_currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden("This action requires the instance user management permission.");
    }

    private static string GenerateRandomPassword(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var buffer = new byte[length];
        RandomNumberGenerator.Fill(buffer);

        var builder = new StringBuilder(length);
        foreach (var item in buffer)
        {
            builder.Append(chars[item % chars.Length]);
        }

        return builder.ToString();
    }
}
