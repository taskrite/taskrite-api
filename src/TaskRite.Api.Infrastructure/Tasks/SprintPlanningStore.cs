using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Reads and records the scope of a sprint. On PostgreSQL the locked sprint row keeps that scope still: every change
/// of its tasks, memberships or columns updates the row's SprintRevision through the triggers and has to wait.
/// </summary>
internal static class SprintPlanningStore
{

    /// <summary>Open and completed story points of a sprint (@SprintId, @ProductId).</summary>
    internal static string ProgressSql(string hint = "") => $"""
        SELECT CAST(COALESCE(SUM(CASE WHEN pc.Status='done' THEN 0 ELSE CAST(COALESCE(t.StoryPoints,0) AS bigint) END),0) AS bigint) AS Remaining,
          CAST(COALESCE(SUM(CASE WHEN pc.Status='done' THEN CAST(COALESCE(t.StoryPoints,0) AS bigint) ELSE 0 END),0) AS bigint) AS Done
        FROM dbo.Tasks t{hint}
        LEFT JOIN dbo.ProductColumns pc{hint} ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
        WHERE t.ProductId=@ProductId AND t.IsDeleted=0 AND EXISTS(
          SELECT 1 FROM dbo.TaskSprintAssignments a{hint} WHERE a.TaskId=t.Id AND a.SprintId=@SprintId AND a.IsDeleted=0)
        """;

    /// <summary>Locks and reads the tasks of a sprint whose row the caller has locked.</summary>
    internal static async Task<ScopeTask[]> LoadScopeAsync(DbConnection connection, DbTransaction tx, int productId, int sprintId)
    {
        var d = connection.Dialect();
        var isPostgreSql = d.Provider == DatabaseProvider.PostgreSql;
        var scope = new { ProductId = productId, SprintId = sprintId };
        // Locked first and read afterwards: a query that waited for a lock still joins the rows of its old snapshot.
        if (isPostgreSql)
            await connection.ExecuteAsync($"""
                SELECT t.Id FROM dbo.Tasks t
                WHERE t.ProductId=@ProductId AND t.IsDeleted=0 AND EXISTS(
                  SELECT 1 FROM dbo.TaskSprintAssignments a WHERE a.SprintId=@SprintId AND a.TaskId=t.Id AND a.IsDeleted=0)
                ORDER BY t.Id{d.ForUpdate("t")}
                """, scope, tx);
        // Both give [{"SprintId":1},{"SprintId":2}].
        var (json, end) = isPostgreSql
            ? ("""CONCAT('[',string_agg(CONCAT('{"SprintId":',a.SprintId,'}'),',' ORDER BY a.Id),']')""", "")
            : ("a.SprintId", " FOR JSON PATH");
        return (await connection.QueryAsync<ScopeTask>($"""
            SELECT t.Id,t.Title,t.StoryPoints,t.SprintRevision,
              CAST(CASE WHEN pc.Status='done' THEN 1 ELSE 0 END AS bit) IsCompleted,
              {d.VersionText("t.ConcurrencyVersion")} Revision,
              (SELECT {json} FROM dbo.TaskSprintAssignments a
               JOIN dbo.TaskSprints ms ON ms.Id=a.SprintId AND ms.ProductId=t.ProductId AND ms.IsDeleted=0
               WHERE a.TaskId=t.Id AND a.IsDeleted=0{end}) MembershipIdsJson
            FROM dbo.Tasks t{d.Hint("UPDLOCK,HOLDLOCK")}
            LEFT JOIN dbo.ProductColumns pc{d.Hint("HOLDLOCK")} ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
            WHERE t.ProductId=@ProductId AND t.IsDeleted=0 AND EXISTS(
              SELECT 1 FROM dbo.TaskSprintAssignments a{d.Hint("UPDLOCK,HOLDLOCK")}
              WHERE a.SprintId=@SprintId AND a.TaskId=t.Id AND a.IsDeleted=0)
            ORDER BY t.Id
            """, scope, tx)).ToArray();
    }

    /// <summary>
    /// Takes the product's sprint lock until the transaction ends, so activation, schedule changes, completion and
    /// daily sampling never interleave. False when the lock is not free within ten seconds.
    /// </summary>
    internal static Task<bool> TryLockProductAsync(DbTransaction tx, int productId)
        => tx.LockAsync($"TaskSprintActivation:{productId}", TimeSpan.FromSeconds(10));

    internal static async Task LockProductAsync(DbTransaction tx, int productId)
    {
        if (!await TryLockProductAsync(tx, productId))
            throw new InvalidOperationException("Could not acquire the sprint lock.");
    }

    /// <summary>
    /// Records what the sprint promised at activation (once per sprint) and its first daily point. The caller holds
    /// the product's sprint lock and has just updated the sprint row.
    /// </summary>
    internal static async Task CaptureCommitmentAsync(DbConnection connection, DbTransaction tx, int sprintId, InstallationTimeZone zone)
    {
        var hint = connection.Dialect().Hint("UPDLOCK,HOLDLOCK");
        await connection.ExecuteAsync($"""
            INSERT INTO dbo.SprintCommitments(SprintId,ProductId,CapturedAtUtc,CalendarDate,StartDate,EndDate,StoryPoints,TaskCount)
            SELECT s.Id,s.ProductId,SYSUTCDATETIME(),{InstallationSqlTime.Today(connection.Dialect(), zone)},
              s.StartDate,s.EndDate,COALESCE(SUM(CAST(t.StoryPoints AS bigint)),0),COUNT(t.Id)
            FROM dbo.TaskSprints s
            LEFT JOIN dbo.Tasks t{hint} ON t.ProductId=s.ProductId AND t.IsDeleted=0 AND EXISTS(
              SELECT 1 FROM dbo.TaskSprintAssignments a{hint} WHERE a.TaskId=t.Id AND a.SprintId=s.Id AND a.IsDeleted=0)
            WHERE s.Id=@SprintId AND NOT EXISTS(SELECT 1 FROM dbo.SprintCommitments{hint} WHERE SprintId=s.Id)
            GROUP BY s.Id,s.ProductId,s.StartDate,s.EndDate
            """, new { SprintId = sprintId }, tx);
        await CaptureDailyAsync(connection, tx, sprintId, zone);
    }

    /// <summary>
    /// Writes or refreshes today's burndown point of an active sprint. The caller holds the product's sprint lock,
    /// so nobody else inserts the same point.
    /// </summary>
    internal static async Task CaptureDailyAsync(DbConnection connection, DbTransaction tx, int sprintId, InstallationTimeZone zone)
    {
        var d = connection.Dialect();
        var hold = d.Hint("HOLDLOCK");
        var sprint = await connection.QuerySingleOrDefaultAsync<SprintDay>(
            $"SELECT ProductId,{InstallationSqlTime.Today(d, zone)} AS Day FROM dbo.TaskSprints WHERE Id=@SprintId AND Status='active' AND IsDeleted=0{d.ForShare()}",
            new { SprintId = sprintId }, tx);
        if (sprint is null)
            return;
        var progress = await connection.QuerySingleAsync<(long Remaining, long Done)>(
            ProgressSql(hold), new { SprintId = sprintId, sprint.ProductId }, tx);
        var changes = await connection.QuerySingleAsync<ScopeChanges>($"""
            SELECT CAST(COALESCE(SUM(CASE WHEN Kind='add' THEN CAST(COALESCE(NewPoints,0) AS bigint) ELSE 0 END),0) AS bigint) AS AddedPoints,
              CAST(COALESCE(SUM(CASE WHEN Kind='remove' THEN CAST(COALESCE(OldPoints,0) AS bigint) ELSE 0 END),0) AS bigint) AS RemovedPoints,
              CAST(COUNT(CASE WHEN Kind='add' THEN 1 END) AS int) AS AddedTasks,CAST(COUNT(CASE WHEN Kind='remove' THEN 1 END) AS int) AS RemovedTasks
            FROM dbo.SprintScopeEvents{hold} WHERE SprintId=@SprintId AND OccurredAtUtc>=@DayStart AND OccurredAtUtc<@DayEnd
            """, new { SprintId = sprintId, DayStart = zone.ToUtc(sprint.Day), DayEnd = zone.ToUtc(sprint.Day.AddDays(1)) }, tx);
        var point = new
        {
            SprintId = sprintId,
            sprint.ProductId,
            sprint.Day,
            progress.Remaining,
            progress.Done,
            changes.AddedPoints,
            changes.RemovedPoints,
            changes.AddedTasks,
            changes.RemovedTasks
        };
        var updated = await connection.ExecuteAsync($"""
            UPDATE dbo.SprintDailySnapshots{d.Hint("UPDLOCK,HOLDLOCK")}
            SET ObservedAtUtc=SYSUTCDATETIME(),RemainingStoryPoints=@Remaining,CompletedStoryPoints=@Done,
              AddedStoryPoints=@AddedPoints,RemovedStoryPoints=@RemovedPoints,AddedTasks=@AddedTasks,RemovedTasks=@RemovedTasks
            WHERE SprintId=@SprintId AND SnapshotDate=@Day
            """, point, tx);
        if (updated == 0)
            await connection.ExecuteAsync("""
                INSERT INTO dbo.SprintDailySnapshots(SprintId,ProductId,SnapshotDate,ObservedAtUtc,RemainingStoryPoints,CompletedStoryPoints,AddedStoryPoints,RemovedStoryPoints,AddedTasks,RemovedTasks)
                VALUES(@SprintId,@ProductId,@Day,SYSUTCDATETIME(),@Remaining,@Done,@AddedPoints,@RemovedPoints,@AddedTasks,@RemovedTasks)
                """, point, tx);
    }

    internal sealed class ScopeTask
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public int? StoryPoints { get; set; }
        public bool IsCompleted { get; set; }
        public long SprintRevision { get; set; }
        public string Revision { get; set; } = "";
        public string MembershipIdsJson { get; set; } = "[]";
    }

    private sealed record SprintDay(int ProductId, DateTime Day);
    private sealed record ScopeChanges(long AddedPoints, long RemovedPoints, int AddedTasks, int RemovedTasks);
}
