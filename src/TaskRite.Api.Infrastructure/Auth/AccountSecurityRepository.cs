using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

public sealed class AccountSecurityRepository : IAccountSecurityRepository
{
    private readonly TaskRiteDatabase _database;

    public AccountSecurityRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<IReadOnlyList<AccountSessionDto>> ListActiveSessionsAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return Array.Empty<AccountSessionDto>();
        await using var connection = _database.CreateConnection();
        // A session is a refresh-token family (AuthSessionId). Rotation adds rows, so the first row is the sign-in
        // and the newest row is the last refresh. Only families with a live token of the current security version
        // count; token values are never read.
        var d = _database.Dialect;
        var rows = await connection.QueryAsync<AccountSessionDto>(new CommandDefinition($@"
            WITH Families AS (
                SELECT r.AuthSessionId,
                       MIN(r.CreatedAt) AS SignedInAt,
                       MAX(r.CreatedAt) AS LastActiveAt,
                       MAX(CASE WHEN r.IsRevoked=0 AND r.ExpiresAt>@now AND r.AuthSecurityVersion=u.AuthSecurityVersion THEN r.ExpiresAt END) AS ExpiresAt
                FROM dbo.RefreshTokens r
                JOIN dbo.Users u ON u.ID=r.UserId
                WHERE r.UserId=@userId AND r.AuthSessionId IS NOT NULL AND u.Is_Delete=0 AND u.Is_Active=1
                GROUP BY r.AuthSessionId
            )
            SELECT f.AuthSessionId AS Id, f.SignedInAt, f.LastActiveAt, f.ExpiresAt,
                   (SELECT{d.Top("1")}x.CreatedByIp FROM dbo.RefreshTokens x WHERE x.UserId=@userId AND x.AuthSessionId=f.AuthSessionId ORDER BY x.CreatedAt DESC, x.Id DESC{d.Limit("1")}) AS IpAddress
            FROM Families f
            WHERE f.ExpiresAt IS NOT NULL
            ORDER BY f.LastActiveAt DESC",
            new { userId, now = TurkeyTime.Now },
            cancellationToken: cancellationToken));
        return rows.ToList();
    }
}
