using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Admin;

public sealed class SystemAdminAuthRepository : ISystemAdminAuthRepository
{
    private readonly TaskRiteDatabase _database;

    public SystemAdminAuthRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<SystemAdminRecord?> GetByUsernameOrEmailAsync(string usernameOrEmail, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<SystemAdminRecord>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("1")}
                Id,
                Username,
                Email,
                DisplayName,
                PasswordHash,
                IsActive,
                RequirePasswordChange,
                MfaEnabled,
                MfaSecretProtected
            FROM dbo.System_Admin_Users
            WHERE IsDeleted = 0
              AND (Username = @Value OR Email = @Value){_database.Dialect.Limit("1")}",
            new { Value = usernameOrEmail }, cancellationToken: cancellationToken));
    }

    // Token routing hints are never authority: every operation rechecks rows under the same admin gate.
    private static async Task GateAsync(DbTransaction tx, int adminId, CancellationToken ct)
    {
        if (!await tx.LockAsync($"TaskRite:AdminRefresh:{adminId}", TimeSpan.FromSeconds(5), ct))
            throw new InvalidOperationException("Admin session operation could not acquire its transaction lock.");
    }

    private static async Task RevokeChainAsync(DbConnection connection, DbTransaction tx, int adminId, string tokenHash, CancellationToken ct)
    {
        var dialect = connection.Dialect();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (string? current = tokenHash; current != null && seen.Add(current);)
        {
            current = await connection.ExecuteScalarAsync<string?>(new CommandDefinition($"""
                UPDATE dbo.System_Admin_RefreshTokens SET IsRevoked=1,RevokedAtUtc=COALESCE(RevokedAtUtc,SYSUTCDATETIME())
                {dialect.Output("inserted.ReplacedByTokenHash")}
                WHERE AdminUserId=@adminId AND TokenHash=@current{dialect.Returning("ReplacedByTokenHash")}
                """, new { adminId, current }, tx, cancellationToken: ct));
        }
    }

    public async Task CreateRefreshTokenAsync(int adminId, string tokenHash, DateTime expiresAtUtc, string ip, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await GateAsync(tx, adminId, cancellationToken);
        var created = await connection.ExecuteAsync(new CommandDefinition($"""
            INSERT INTO dbo.System_Admin_RefreshTokens(AdminUserId,TokenHash,ExpiresAtUtc,CreatedByIp)
            SELECT Id,@tokenHash,CAST(@expiresAtUtc AS datetime2),@ip FROM dbo.System_Admin_Users {_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id=@adminId AND IsActive=1 AND IsDeleted=0{_database.Dialect.ForUpdate()}
            """, new { adminId, tokenHash, expiresAtUtc, ip }, tx, cancellationToken: cancellationToken));
        if (created != 1)
            throw new InvalidOperationException("Admin session is unavailable.");
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<SystemAdminRecord?> RotateRefreshTokenAsync(string oldTokenHash, string newTokenHash, DateTime expiresAtUtc, string ip, CancellationToken cancellationToken = default)
    {
        if (oldTokenHash == newTokenHash)
            throw new ArgumentException("Rotation requires a fresh token.");
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var adminId = await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            "SELECT AdminUserId FROM dbo.System_Admin_RefreshTokens WHERE TokenHash=@oldTokenHash", new { oldTokenHash }, cancellationToken: cancellationToken));
        if (adminId is null)
            return null;
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await GateAsync(tx, adminId.Value, cancellationToken);
        var admin = await connection.QuerySingleOrDefaultAsync<SystemAdminRecord>(new CommandDefinition($"""
            SELECT u.Id,u.Username,u.Email,u.DisplayName,u.PasswordHash,u.IsActive,u.RequirePasswordChange,u.MfaEnabled,u.MfaSecretProtected
            FROM dbo.System_Admin_Users u {_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}
            JOIN dbo.System_Admin_RefreshTokens t {_database.Dialect.Hint("UPDLOCK,HOLDLOCK")} ON t.AdminUserId=u.Id
            WHERE u.Id=@adminId AND t.TokenHash=@oldTokenHash AND t.IsRevoked=0
                AND t.ExpiresAtUtc>SYSUTCDATETIME() AND u.IsActive=1 AND u.IsDeleted=0{_database.Dialect.ForUpdate()}
            """, new { adminId, oldTokenHash }, tx, cancellationToken: cancellationToken));
        if (admin is null)
        {
            // Consumed/expired tokens also invalidate their successors. Independent login roots are untouched.
            await RevokeChainAsync(connection, tx, adminId.Value, oldTokenHash, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return null;
        }
        // The gate and the locked row keep the old token as it was read above.
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.System_Admin_RefreshTokens SET IsRevoked=1,RevokedAtUtc=SYSUTCDATETIME(),ReplacedByTokenHash=@newTokenHash
                WHERE AdminUserId=@adminId AND TokenHash=@oldTokenHash;
            INSERT INTO dbo.System_Admin_RefreshTokens(AdminUserId,TokenHash,ExpiresAtUtc,CreatedByIp)
                VALUES(@adminId,@newTokenHash,@expiresAtUtc,@ip);
            """, new { adminId, oldTokenHash, newTokenHash, expiresAtUtc, ip }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
        return admin;
    }

    public Task RevokeRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        RevokeSelectedAsync(null, tokenHash, null, cancellationToken);

    public Task RevokeSessionAsync(int adminId, Guid session, CancellationToken cancellationToken = default) =>
        RevokeSelectedAsync(adminId, null, session.ToString("N"), cancellationToken);

    private async Task RevokeSelectedAsync(int? adminId, string? tokenHash, string? sessionKey, CancellationToken ct)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(ct);
        adminId ??= await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            "SELECT AdminUserId FROM dbo.System_Admin_RefreshTokens WHERE TokenHash=@tokenHash", new { tokenHash }, cancellationToken: ct));
        if (adminId is null)
            return;
        await using var tx = await connection.BeginTransactionAsync(ct);
        await GateAsync(tx, adminId.Value, ct);
        var hashes = await connection.QueryAsync<string>(new CommandDefinition($"""
            SELECT TokenHash FROM dbo.System_Admin_RefreshTokens {_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE AdminUserId=@adminId AND ((@tokenHash IS NOT NULL AND TokenHash=@tokenHash)
                OR (@sessionKey IS NOT NULL AND LEFT(TokenHash,32)=@sessionKey)){_database.Dialect.ForUpdate()}
            """, new { adminId, tokenHash, sessionKey }, tx, cancellationToken: ct));
        foreach (var hash in hashes)
            await RevokeChainAsync(connection, tx, adminId.Value, hash, ct);
        await tx.CommitAsync(ct);
    }

    public async Task RevokeAllRefreshTokensAsync(int adminId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await GateAsync(tx, adminId, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.System_Admin_RefreshTokens SET IsRevoked=1,RevokedAtUtc=SYSUTCDATETIME()
            WHERE AdminUserId = @AdminId AND IsRevoked=0
            """, new { adminId }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
    }

    public async Task UpdateLastLoginAsync(int adminId, string ip, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.System_Admin_Users
            SET LastLoginAtUtc = SYSUTCDATETIME(),
                LastLoginIp = @Ip
            WHERE Id = @AdminId",
            new { AdminId = adminId, Ip = ip }, cancellationToken: cancellationToken));
    }
}
