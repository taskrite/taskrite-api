using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Application.UserProfiles.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class UserProfilesController : ControllerBase
{
    private readonly IUserProfileService _userProfileService;

    public UserProfilesController(IUserProfileService userProfileService)
    {
        _userProfileService = userProfileService;
    }

    [HttpGet]
    public async Task<IActionResult> GetUserProfile([FromQuery] int productId)
    {
        try
        {
            var result = await _userProfileService.GetProfileAsync(productId, HttpContext.RequestAborted);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not load the user profile");

            return Ok(result.Value);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not load the user profile" });
        }
    }

    [HttpPost("avatar-base64")]
    [Consumes("application/json")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> UploadAvatarBase64([FromQuery] int productId, [FromBody] Base64AvatarUploadRequestDto request)
    {
        try
        {
            var result = await _userProfileService.UploadAvatarAsync(productId, new AvatarUploadRequest
            {
                FileName = request?.FileName,
                MimeType = request?.MimeType,
                Base64Data = request?.Base64Data
            });

            if (!result.Succeeded)
                return ToErrorResult(result, "Could not upload the profile photo");

            return Ok(new { avatarUrl = result.Value!.AvatarUrl });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not upload the profile photo" });
        }
    }

    [HttpDelete("avatar")]
    public async Task<IActionResult> DeleteAvatar([FromQuery] int productId)
    {
        try
        {
            var result = await _userProfileService.DeleteAvatarAsync(productId);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not remove the profile photo");

            return Ok(new SuccessResponseDto
            {
                Message = "Profile photo removed",
                Success = true
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not remove the profile photo" });
        }
    }

    [HttpPut]
    public async Task<IActionResult> UpdateUserProfile([FromQuery] int productId, [FromBody] UpdateUserProfileDto dto)
    {
        try
        {
            var result = await _userProfileService.UpdateProfileAsync(productId, new UpdateUserProfileRequest
            {
                Name = dto?.Name,
                SurName = dto?.SurName,
                Description = dto?.Description
            });

            if (!result.Succeeded)
                return ToErrorResult(result, "Could not update the profile");

            return Ok(new UpdateProfileResponseDto
            {
                Message = "Profile updated",
                Name = result.Value!.Name,
                SurName = result.Value.SurName,
                Description = result.Value.Description
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not update the profile" });
        }
    }

    private IActionResult ToErrorResult(OperationResult result, string fallbackMessage) => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult<T>(OperationResult<T> result, string fallbackMessage) => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult(OperationErrorType errorType, string? resultMessage, string fallbackMessage)
    {
        var body = new ApiErrorMessageDto { message = resultMessage ?? fallbackMessage };
        return errorType switch
        {
            OperationErrorType.Validation => BadRequest(body),
            OperationErrorType.Unauthorized => Unauthorized(body),
            OperationErrorType.Forbidden => StatusCode(403, body),
            OperationErrorType.NotFound => NotFound(body),
            _ => StatusCode(500, new ErrorResponseDto { Message = fallbackMessage })
        };
    }
}
