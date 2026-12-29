using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Sprint events are stored with the change that caused them and sent afterwards, so a crash cannot lose one.</summary>
internal static class SprintEventOutbox
{
    internal static Task EnqueueAsync(DbConnection connection, DbTransaction tx, int sprintId, int productId, string eventName) => connection.ExecuteAsync(
        "INSERT INTO dbo.SprintEventOutbox(Id,SprintId,ProductId,EventName) VALUES(NEWID(),@sprintId,@productId,@eventName)", new { sprintId, productId, eventName }, tx);

    internal static async Task DrainAsync(TaskRiteDatabase database, IRealtimeNotifier hub, CancellationToken ct)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(ct);
        // Claim a bounded batch atomically. Expired claims are safe to retry; consumers reload data.
        // READPAST needs this level, and a pooled connection can still have the level of its last transaction.
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var d = database.Dialect;
        var events = (await connection.QueryAsync<Event>(new CommandDefinition($"""
            WITH batch AS(SELECT{d.Top("50")} Id FROM dbo.SprintEventOutbox{d.Hint("UPDLOCK,READPAST,ROWLOCK")}
              WHERE DeliveredAtUtc IS NULL AND (LeaseUntilUtc IS NULL OR LeaseUntilUtc<SYSUTCDATETIME()) ORDER BY CreatedAtUtc{d.Limit("50")}{d.ForUpdateSkipLocked()})
            UPDATE dbo.SprintEventOutbox SET LeaseUntilUtc={d.DateAdd("minute", "2", "SYSUTCDATETIME()")}
            {d.Output("inserted.Id,inserted.SprintId,inserted.ProductId,inserted.EventName")}
            WHERE Id IN (SELECT Id FROM batch){d.Returning("Id,SprintId,ProductId,EventName")}
            """, transaction: tx, cancellationToken: ct))).ToArray();
        await tx.CommitAsync(ct);
        foreach (var item in events)
        {
            await hub.Clients.Group(SignalRGroupNames.Product(item.ProductId))
                .SendAsync(item.EventName, new { item.SprintId, item.ProductId, EventId = item.Id }, ct);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.SprintEventOutbox SET DeliveredAtUtc=SYSUTCDATETIME(),LeaseUntilUtc=NULL WHERE Id=@Id",
                new { item.Id },
                cancellationToken: ct));
        }
    }

    private sealed record Event(Guid Id, int SprintId, int ProductId, string EventName);
}
