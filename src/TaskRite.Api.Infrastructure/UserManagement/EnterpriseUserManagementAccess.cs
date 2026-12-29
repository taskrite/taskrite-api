using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;
namespace TaskRite.Api.Infrastructure.UserManagement;

internal static class EnterpriseUserManagementAccess
{
    internal const string Predicate = @"EXISTS(SELECT 1 FROM dbo.Enterprise_UserManagement_Grants g
        JOIN dbo.Users actor ON actor.ID=g.UserId
        WHERE g.UserId=@ActorUserId AND g.IsEnabled=1 AND actor.Is_Active=1 AND actor.Is_Delete=0)";
    internal static async Task<bool> AllowedAsync(DbConnection connection, int actorUserId, CancellationToken ct, DbTransaction? tx = null)
    {
        if (actorUserId <= 0)
            return false;
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN " + Predicate + " THEN 1 ELSE 0 END AS bit)", new { ActorUserId = actorUserId }, tx, cancellationToken: ct));
    }
    // Caller holds a locking transaction; grant and actor locks live through commit.
    internal static async Task RequireAsync(DbConnection connection, DbTransaction tx, int actorUserId, bool enterprise, CancellationToken ct)
    {
        // Lock first: the check below then sees what a concurrent revocation has committed.
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT 1 FROM dbo.Enterprise_UserManagement_Grants g JOIN dbo.Users actor ON actor.ID=g.UserId WHERE g.UserId=@actorUserId" + connection.Dialect().ForShare(),
            new { actorUserId }, tx, cancellationToken: ct));
        if (!enterprise || !await AllowedAsync(connection, actorUserId, ct, tx))
            throw new UnauthorizedAccessException("Instance user management permission denied.");
    }
}
