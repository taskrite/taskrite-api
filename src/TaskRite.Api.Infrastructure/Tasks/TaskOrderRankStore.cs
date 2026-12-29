using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Writes dbo.TaskOrderRanks. Needs migration 0061, see <see cref="TaskOrderingSchema"/>.</summary>
internal static class TaskOrderRankStore
{
    // SQL Server only: PostgreSQL has INSERT … ON CONFLICT instead.
    private const string SqlServerSave = @"
            DECLARE @rows TABLE(TaskId int NOT NULL PRIMARY KEY, Rank int NOT NULL);
            INSERT @rows(TaskId, Rank)
            SELECT TaskId, Rank FROM OPENJSON(@Json) WITH (TaskId int '$.TaskId', Rank int '$.Rank');

            UPDATE r SET r.Rank = x.Rank, r.ProductId = @ProductId, r.UpdatedAt = SYSUTCDATETIME(), r.UpdatedBy = @UserId
            FROM dbo.TaskOrderRanks r WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN @rows x ON x.TaskId = r.TaskId
            WHERE r.Scope = @Scope;

            INSERT INTO dbo.TaskOrderRanks(TaskId, Scope, ProductId, Rank, UpdatedBy)
            SELECT x.TaskId, @Scope, @ProductId, x.Rank, @UserId
            FROM @rows x
            WHERE NOT EXISTS (SELECT 1 FROM dbo.TaskOrderRanks r WITH (UPDLOCK, HOLDLOCK) WHERE r.TaskId = x.TaskId AND r.Scope = @Scope);";

    private const string PostgreSqlSave = """
            INSERT INTO dbo.TaskOrderRanks(TaskId, Scope, ProductId, Rank, UpdatedBy)
            SELECT x."TaskId", @Scope, @ProductId, x."Rank", @UserId
            FROM json_to_recordset(CAST(@Json AS json)) AS x("TaskId" int, "Rank" int)
            ON CONFLICT (TaskId, Scope) DO UPDATE
            SET Rank = excluded.Rank, ProductId = excluded.ProductId, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = excluded.UpdatedBy
            """;

    /// <summary>The caller has locked the tasks.</summary>
    public static Task SaveAsync(
        DbConnection connection, DbTransaction tx, int productId, string scope, IReadOnlyList<TaskOrderRankDto> ranks, int userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            connection.Dialect().Provider == DatabaseProvider.PostgreSql ? PostgreSqlSave : SqlServerSave,
            new { Json = JsonSerializer.Serialize(ranks), ProductId = productId, Scope = scope, UserId = userId },
            tx, cancellationToken: cancellationToken));
}
