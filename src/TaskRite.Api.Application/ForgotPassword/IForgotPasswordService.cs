using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ForgotPassword.Models;

namespace TaskRite.Api.Application.ForgotPassword;

public interface IForgotPasswordService
{
    Task<OperationResult<ForgotPasswordSuccessResponseDto>> SendCodeAsync(SendCodeDto dto, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<ResetTokenDto>> VerifyCodeAsync(VerifyCodeDto dto, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<ForgotPasswordSuccessResponseDto>> ResetPasswordAsync(ResetPasswordDto dto, string clientIp, CancellationToken cancellationToken = default);
}


