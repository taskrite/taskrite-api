using System.Data.Common;
using Dapper;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql;

/// <summary>
/// Locks on a name instead of a row: sp_getapplock on SQL Server, advisory locks on PostgreSQL. They protect
/// decisions about rows that may not exist yet.
/// </summary>
public static class DatabaseLocks
{
    private const string PostgreSqlKey = "hashtextextended(@resource COLLATE \"C\", 0)";
    private const string Savepoint = "taskrite_lock";

    /// <summary>
    /// Waits until this transaction owns the lock; it ends with the transaction. Returns false after the timeout,
    /// and the transaction can go on.
    /// </summary>
    public static Task<bool> LockAsync(this DbTransaction transaction, string resource, TimeSpan timeout, CancellationToken ct = default)
        => LockAsync(transaction, resource, timeout, shared: false, ct);

    /// <summary>Like <see cref="LockAsync(DbTransaction, string, TimeSpan, CancellationToken)"/>, but several transactions can share it.</summary>
    public static Task<bool> LockSharedAsync(this DbTransaction transaction, string resource, TimeSpan timeout, CancellationToken ct = default)
        => LockAsync(transaction, resource, timeout, shared: true, ct);

    private static async Task<bool> LockAsync(DbTransaction transaction, string resource, TimeSpan timeout, bool shared, CancellationToken ct)
    {
        var connection = transaction.Connection ?? throw new InvalidOperationException("The transaction has ended.");
        var milliseconds = (int)timeout.TotalMilliseconds;
        // The command must outlive the wait for the lock.
        var commandTimeout = milliseconds / 1000 + 5;
        if (connection.Dialect().Provider == DatabaseProvider.SqlServer)
        {
            return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode=@mode,@LockOwner='Transaction',@LockTimeout=@milliseconds;
                SELECT @result;
                """, new { resource, mode = shared ? "Shared" : "Exclusive", milliseconds }, transaction, commandTimeout, cancellationToken: ct)) >= 0;
        }

        // PostgreSQL ends the whole transaction after an error, so a timeout goes back to this point.
        await transaction.SaveAsync(Savepoint, ct);
        try
        {
            var function = shared ? "pg_advisory_xact_lock_shared" : "pg_advisory_xact_lock";
            // 0 would mean to wait forever.
            await connection.ExecuteAsync(new CommandDefinition(
                $"SELECT set_config('lock_timeout', @wait, true); SELECT {function}({PostgreSqlKey}); SELECT set_config('lock_timeout', '0', true);",
                new { resource, wait = Math.Max(1, milliseconds) + "ms" }, transaction, commandTimeout, cancellationToken: ct));
            await transaction.ReleaseAsync(Savepoint, ct);
            return true;
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            await transaction.RollbackAsync(Savepoint, ct);
            return false;
        }
    }

    /// <summary>
    /// Takes a lock that belongs to the connection, without waiting. Use a connection from
    /// <see cref="TaskRiteDatabase.CreateDedicatedConnection"/>, so that the lock ends with the process.
    /// </summary>
    public static async Task<bool> TryLockSessionAsync(this DbConnection connection, string resource, CancellationToken ct = default)
    {
        const int commandTimeout = 5;
        if (connection.Dialect().Provider == DatabaseProvider.PostgreSql)
            return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                $"SELECT pg_try_advisory_lock({PostgreSqlKey})", new { resource }, commandTimeout: commandTimeout, cancellationToken: ct));
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0;
            SELECT @result;
            """, new { resource }, commandTimeout: commandTimeout, cancellationToken: ct)) >= 0;
    }

    public static Task<bool> HoldsSessionLockAsync(this DbConnection connection, string resource, CancellationToken ct = default)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            connection.Dialect().Provider == DatabaseProvider.PostgreSql
                // pg_locks shows the two halves of the 64-bit key.
                ? $"""
                   SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype='advisory' AND pid=pg_backend_pid() AND granted AND mode='ExclusiveLock' AND objsubid=1
                     AND (classid::bigint << 32 | objid::bigint) = {PostgreSqlKey})
                   """
                : "SELECT CAST(CASE WHEN APPLOCK_MODE('public',@resource,'Session')='Exclusive' THEN 1 ELSE 0 END AS bit)",
            new { resource }, commandTimeout: 5, cancellationToken: ct));
}
