namespace TaskRite.Api.Application.Auth;

public interface IAuthTokenService
{
    string GenerateAccessToken(int userId, string username, string role);
    string GenerateAccessToken(int userId, string username, string role, Guid sessionId)
        => GenerateAccessToken(userId, username, role);
    string GenerateRefreshToken();
}

