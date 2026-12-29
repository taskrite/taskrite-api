using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Auth;

public interface IAuthService
{
    Task<OperationResult<RegisterResponse>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<VerifyEmailResponseDto>> LoginAsync(LoginRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<AuthSuccessResponseDto>> ResendVerificationAsync(ResendVerificationRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<VerifyEmailLinkResponseDto>> VerifyEmailAsync(string token, CancellationToken cancellationToken = default);
    Task<OperationResult<LoginResponse>> VerifyLoginOtpAsync(VerifyLoginOtpRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<AuthSuccessResponseDto>> VerifyPasswordAsync(int userId, VerifyPasswordRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<AuthTokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, string clientIp, CancellationToken cancellationToken = default);
    Task<OperationResult<AuthSuccessResponseDto>> LogoutAsync(int userId, RefreshTokenRequest request, CancellationToken cancellationToken = default);
}



