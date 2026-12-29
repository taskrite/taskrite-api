using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

// Call only on the mutation connection inside its locking transaction (BeginLockingTransactionAsync).
// Membership, role, product, actor and server-owned relationships stay locked until commit. The event row comes first:
// whoever changes the event or its invitations owns it alone, everybody else shares it.
// Every check throws UnauthorizedAccessException when it fails.
internal static class CalendarMutationAccess
{
    internal static async Task RequireProductAsync(DbConnection connection, DbTransaction tx, int productId, int userId, CancellationToken ct)
    {
        if (!await ProductMutationAccess.AuthorizeAsync(connection, tx, productId, userId, cancellationToken: ct))
            throw new UnauthorizedAccessException("Calendar Product access is no longer valid.");
    }

    /// <summary>Returns the event's product.</summary>
    internal static async Task<int> RequireOwnerAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, CancellationToken ct)
    {
        var scope = await RequireEventAsync(connection, tx, eventId, userId, connection.Dialect().ForUpdate(), ct);
        if (scope.OwnerUserId != userId)
            throw new UnauthorizedAccessException("Only the event owner may edit this event.");
        return scope.ProductId;
    }

    internal static async Task RequireParticipantAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, CancellationToken ct)
    {
        await RequireEventAsync(connection, tx, eventId, userId, connection.Dialect().ForShare(), ct);
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.CalendarEventParticipants
            WHERE CalendarEventId=@eventId AND UserId=@userId AND IsDeleted=0{connection.Dialect().ForUpdate()}) THEN 1 ELSE 0 END AS bit)",
            new { eventId, userId }, tx, cancellationToken: ct)))
            throw new UnauthorizedAccessException("Calendar invitation is not owned by this actor.");
    }

    internal static async Task RequireViewerAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, CancellationToken ct)
    {
        var stay = connection.Dialect().ForShare();
        await RequireEventAsync(connection, tx, eventId, userId, stay, ct);
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.CalendarEvents e WHERE e.Id=@eventId AND e.IsDeleted=0 AND (
                e.OwnerUserId=@userId OR EXISTS(SELECT 1 FROM dbo.CalendarEventParticipants ep WHERE ep.CalendarEventId=e.Id AND ep.UserId=@userId AND ep.IsDeleted=0{stay})
                OR (e.Visibility IN ('Team','Company') AND EXISTS(SELECT 1 FROM dbo.Product_Users pu WHERE pu.Product_ID=e.ProductId AND pu.User_ID=@userId AND ISNULL(pu.IS_DELETED,0)=0{stay}))
                OR (e.Visibility='Department' AND EXISTS(SELECT 1 FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
                    WHERE du.User_ID=@userId AND du.Is_Deleted=0 AND d.Is_Deleted=0 AND d.ID=e.DepartmentId AND d.Product_ID=e.ProductId{stay}))
            )) THEN 1 ELSE 0 END AS bit)", new { eventId, userId }, tx, cancellationToken: ct)))
            throw new UnauthorizedAccessException("Calendar event is not visible to this actor.");
    }

    /// <summary>The event's department and related task must belong to the same product, and the task must be within the actor's scope.</summary>
    internal static async Task RequireRelationsAsync(DbConnection connection, DbTransaction tx, int productId, int userId,
        int? departmentId, int? taskId, CancellationToken ct)
    {
        if (departmentId.HasValue && !await connection.ExecuteScalarAsync<bool>(new CommandDefinition($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Departments WHERE ID=@departmentId AND Product_ID=@productId AND ISNULL(Is_Deleted,0)=0{connection.Dialect().ForShare()})
                THEN 1 ELSE 0 END AS bit)", new { departmentId, productId }, tx, cancellationToken: ct)))
            throw new UnauthorizedAccessException("Calendar department belongs to another Product or is inactive.");
        if (!await ProductMutationAccess.TaskAsync(connection, tx, productId, userId, taskId, ct))
            throw new UnauthorizedAccessException("Calendar related task is outside the authorized scope.");
    }

    private static async Task<EventScope> RequireEventAsync(DbConnection connection, DbTransaction tx, int eventId, int userId, string rowLock, CancellationToken ct)
    {
        var scope = await connection.QuerySingleOrDefaultAsync<EventScope>(new CommandDefinition(
            "SELECT ProductId,OwnerUserId FROM dbo.CalendarEvents WHERE Id=@eventId AND IsDeleted=0" + rowLock,
            new { eventId }, tx, cancellationToken: ct))
            ?? throw new UnauthorizedAccessException("Calendar event is unavailable.");
        await RequireProductAsync(connection, tx, scope.ProductId, userId, ct);
        return scope;
    }

    private sealed class EventScope
    {
        public int ProductId { get; set; }
        public int OwnerUserId { get; set; }
    }
}
