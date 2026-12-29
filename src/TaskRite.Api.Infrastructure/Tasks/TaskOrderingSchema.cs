using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Detects migration 0061 (dbo.TaskOrderRanks). Readers degrade to the legacy BacklogOrder ordering
/// until the table exists, so deploying the API before the migration never breaks task lists.
/// A positive result is cached for the process; a negative one is re-probed after a short interval.
/// </summary>
public static class TaskOrderingSchema
{
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromSeconds(60);
    private static volatile bool _available;
    private static long _checkedAtTicks;

    public static bool Available => _available;

    public static async Task<bool> EnsureAsync(DbConnection connection, DbTransaction? tx = null, CancellationToken ct = default)
    {
        if (_available)
            return true;
        var last = Interlocked.Read(ref _checkedAtTicks);
        if (last != 0 && DateTime.UtcNow.Ticks - last < NegativeTtl.Ticks)
            return false;
        // A failed probe says nothing about the table: it reaches the caller and is not remembered.
        _available = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.TaskOrderRanks', N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit)",
            transaction: tx, commandTimeout: 5, cancellationToken: ct));
        Interlocked.Exchange(ref _checkedAtTicks, DateTime.UtcNow.Ticks);
        return _available;
    }

    /// <summary>Select-list columns. Must be used together with <see cref="Joins"/>.</summary>
    public static string Columns() => _available
        ? "tor_board.Rank AS BoardRank, tor_backlog.Rank AS BacklogRank,"
        : "CAST(NULL AS int) AS BoardRank, CAST(NULL AS int) AS BacklogRank,";

    public static string Joins(string alias = "t") => _available
        ? $@"
        LEFT JOIN dbo.TaskOrderRanks tor_board ON tor_board.TaskId = {alias}.Id AND tor_board.Scope = 'board'
        LEFT JOIN dbo.TaskOrderRanks tor_backlog ON tor_backlog.TaskId = {alias}.Id AND tor_backlog.Scope = 'backlog'"
        : string.Empty;

    /// <summary>Effective backlog position: explicit rank first, then the legacy BacklogOrder.</summary>
    public static string BacklogOrderExpression(string alias = "t") => _available
        ? $"ISNULL(COALESCE(tor_backlog.Rank, {alias}.BacklogOrder), 999999)"
        : $"ISNULL({alias}.BacklogOrder, 999999)";

    /// <summary>GROUP BY additions for grouped projections.</summary>
    public static string GroupBy() => _available ? ", tor_board.Rank, tor_backlog.Rank" : string.Empty;
}
