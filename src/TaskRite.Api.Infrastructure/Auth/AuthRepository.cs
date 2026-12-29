using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.Infrastructure.Auth;

public sealed partial class AuthRepository : IAuthRepository
{
    private const string VerificationUserSelect = @"
            SELECT
                u.ID AS UserId,
                u.Username,
                ISNULL(up.Name, u.Name) AS Name,
                ISNULL(u.Mail, '') AS Email,
                ISNULL(a.Name, '') AS AccountName,
                ISNULL(p.Name, '') AS WorkspaceName,
                u.Is_Active AS IsActive,
                ISNULL(u.IsEmailVerified, 0) AS IsEmailVerified,
                CAST(CASE WHEN p.ID IS NULL THEN 0 ELSE 1 END AS bit) AS HasWorkspace
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN dbo.Accounts a ON a.OwnerUserId = u.ID
            LEFT JOIN dbo.Products p ON p.ID = (
                SELECT MIN(first.ID) FROM dbo.Products first WHERE first.AccountId = a.Id AND first.Deleted_At IS NULL
            )";

    private readonly TaskRiteDatabase _database;
    private readonly RefreshTokenFingerprintPolicy _refreshTokens;
    private readonly Lazy<LoginOtpProtection> _loginOtps;
    private readonly IDistributedRateLimiter? _rateLimiter;

    public AuthRepository(IConfiguration configuration, RefreshTokenFingerprintPolicy? refreshTokens = null, IDistributedRateLimiter? rateLimiter = null)
    {
        _refreshTokens = refreshTokens ?? new RefreshTokenFingerprintPolicy(configuration);
        _loginOtps = new Lazy<LoginOtpProtection>(() => new LoginOtpProtection(configuration));
        _rateLimiter = rateLimiter;
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Users WHERE Username = @Username AND Is_Delete = 0",
            new { Username = username }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Users WHERE Mail = @Email AND Is_Delete = 0",
            new { Email = email }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<AuthUserRecord?> GetUserForLoginAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<AuthUserRecord>(new CommandDefinition(@"
            SELECT
                u.ID AS UserId,
                u.Username,
                u.Password AS PasswordHash,
                u.Role_ID AS RoleId,
                ISNULL(up.Name, '') AS Name,
                ISNULL(u.Mail, '') AS Email,
                u.Is_Active AS IsActive,
                u.IsEmailVerified AS IsEmailVerified
            FROM dbo.Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            WHERE Username = @Username AND Is_Delete = 0",
            new { Username = username }, cancellationToken: cancellationToken));
    }

    public async Task<AuthVerificationUserRecord?> GetUserForVerificationAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<AuthVerificationUserRecord>(new CommandDefinition(VerificationUserSelect + @"
            WHERE u.Username = @Username
              AND u.Is_Delete = 0",
            new { Username = username }, cancellationToken: cancellationToken));
    }

    public async Task<string> EnsureEmailVerificationTokenAsync(int userId, string candidate, DateTime expiry, CancellationToken cancellationToken = default)
    {
        await using var c = _database.CreateConnection();
        await SqlTextStorage.RequireAsync(c, null, cancellationToken, new StoredText("dbo.Users", "EmailVerificationToken", candidate, "Verification request"));
        await c.OpenAsync(cancellationToken);
        await using var transaction = await c.BeginTransactionAsync(cancellationToken);
        // The update locks the user, so that parallel requests agree on one token.
        await c.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Users SET
              EmailVerificationToken=CASE WHEN NULLIF(EmailVerificationToken,'') IS NULL OR EmailVerificationTokenExpiry<={TurkeySqlTime.Now} OR EmailVerificationTokenExpiry IS NULL THEN @candidate ELSE EmailVerificationToken END,
              EmailVerificationTokenExpiry=CASE WHEN NULLIF(EmailVerificationToken,'') IS NULL OR EmailVerificationTokenExpiry<={TurkeySqlTime.Now} OR EmailVerificationTokenExpiry IS NULL THEN @expiry ELSE EmailVerificationTokenExpiry END
            WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1 AND IsEmailVerified=0",
            new { userId, candidate, expiry }, transaction, cancellationToken: cancellationToken));
        var token = await c.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT EmailVerificationToken FROM dbo.Users WHERE ID=@userId AND Is_Delete=0 AND Is_Active=1 AND IsEmailVerified=0",
            new { userId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return token ?? throw new InvalidOperationException("Verification request no longer available.");
    }

    public async Task<AuthVerificationUserRecord?> ClaimEmailVerificationTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            var user = await connection.QueryFirstOrDefaultAsync<AuthVerificationUserRecord>(new CommandDefinition(VerificationUserSelect + $@"
                WHERE u.EmailVerificationToken = @Token
                  AND u.EmailVerificationTokenExpiry > {TurkeySqlTime.Now}
                  AND u.IsEmailVerified = 0
                  AND u.Is_Delete = 0
                  AND u.Is_Active = 1",
                new { Token = token }, transaction, cancellationToken: cancellationToken));

            if (user == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }

            // Of parallel requests with the same token only one still finds it here.
            var claimed = await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE dbo.Users
                SET IsEmailVerified = 1,
                    EmailVerificationToken = NULL,
                    EmailVerificationTokenExpiry = NULL
                WHERE ID = @UserId
                  AND EmailVerificationToken = @Token",
                new { user.UserId, Token = token }, transaction, cancellationToken: cancellationToken));
            if (claimed == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }
            await PendingInvitationBinding.BindToVerifiedUserAsync(connection, transaction, user.UserId, user.Email, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            user.IsEmailVerified = true;
            return user;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<AuthSmtpSettings?> GetActiveSmtpSettingsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<AuthSmtpSettings>(new CommandDefinition($@"
            SELECT{_database.Dialect.Top("1")}
                Host,
                Port,
                Username,
                Password,
                Enable_Ssl AS EnableSsl,
                From_Email AS FromEmail,
                From_Name AS FromName
            FROM dbo.Smtp_Settings
            WHERE Is_Deleted = 0 AND Is_Active = 1
            ORDER BY ID DESC{_database.Dialect.Limit("1")}",
            cancellationToken: cancellationToken));
    }

    public async Task<(string PasswordHash, bool IsActive)?> GetPasswordVerificationUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<PasswordVerificationRow>(new CommandDefinition(@"
            SELECT Password AS PasswordHash, Is_Active AS IsActive
            FROM dbo.Users
            WHERE ID = @UserId AND Is_Delete = 0",
            new { UserId = userId }, cancellationToken: cancellationToken));

        return row == null ? null : (row.PasswordHash, row.IsActive);
    }

    public async Task<bool> UpdatePasswordHashAsync(int userId, string expectedCurrentHash, string passwordHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(expectedCurrentHash))
            return false;
        await using var connection = _database.CreateConnection();
        await SqlTextStorage.RequireAsync(connection, null, cancellationToken, new StoredText("dbo.Users", "Password", passwordHash, "Credential"));
        var rows = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Users
            SET Password = @PasswordHash
            WHERE ID = @UserId
              AND Is_Delete = 0
              AND Password COLLATE Latin1_General_100_BIN2 = @ExpectedCurrentHash",
            new { UserId = userId, PasswordHash = passwordHash, ExpectedCurrentHash = expectedCurrentHash }, cancellationToken: cancellationToken));
        return rows > 0;
    }

    private sealed class PasswordVerificationRow
    {
        public string PasswordHash { get; set; } = string.Empty;
        public bool IsActive { get; set; }
    }
}
