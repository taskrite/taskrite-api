using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Security.RateLimiting;

public sealed class SqlRateLimitCounterStore : IRateLimitCounterStore
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private readonly TaskRiteDatabase _database;

    public SqlRateLimitCounterStore(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.Find(configuration, "Default")
            ?? TaskRiteDatabase.Find(configuration, "Dashboard")
            ?? throw new InvalidOperationException("Default connection string is required for distributed rate limiting.");
    }

    public async Task<RateLimitCounterSnapshot?> GetAsync(string keyHash, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<RateLimitCounterRow>(new CommandDefinition(@"
SELECT CounterValue, ExpiresAtUtc
FROM dbo.Distributed_Rate_Limit_Counters
WHERE KeyHash = @KeyHash AND ExpiresAtUtc > @NowUtc;",
            new { KeyHash = keyHash, NowUtc = now.UtcDateTime },
            cancellationToken: cancellationToken));

        return row == null
            ? null
            : new RateLimitCounterSnapshot(row.CounterValue, new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAtUtc, DateTimeKind.Utc)));
    }

    public async Task<RateLimitCounterSnapshot> IncrementAsync(string keyHash, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        // The row may not exist yet, so the key itself is locked.
        if (!await transaction.LockAsync("TaskRite:RateLimit:" + keyHash, LockTimeout, cancellationToken))
            throw new TimeoutException("The rate limit counter is busy.");

        try
        {
            // On SQL Server the read must not share the gap for a new counter, or parallel inserts next to each other deadlock.
            var row = await connection.QueryFirstOrDefaultAsync<RateLimitCounterRow>(new CommandDefinition($@"
SELECT CounterValue, ExpiresAtUtc
FROM dbo.Distributed_Rate_Limit_Counters{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
WHERE KeyHash = @KeyHash;",
                new { KeyHash = keyHash },
                transaction,
                cancellationToken: cancellationToken));

            RateLimitCounterSnapshot snapshot;
            var nowUtc = now.UtcDateTime;
            if (row == null)
            {
                var expiresAt = nowUtc.Add(window);
                await connection.ExecuteAsync(new CommandDefinition(@"
INSERT INTO dbo.Distributed_Rate_Limit_Counters (KeyHash, CounterValue, WindowStartedAtUtc, ExpiresAtUtc, UpdatedAtUtc)
VALUES (@KeyHash, 1, @NowUtc, @ExpiresAtUtc, @NowUtc);",
                    new { KeyHash = keyHash, NowUtc = nowUtc, ExpiresAtUtc = expiresAt },
                    transaction,
                    cancellationToken: cancellationToken));
                snapshot = new RateLimitCounterSnapshot(1, new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)));
            }
            else if (row.ExpiresAtUtc <= nowUtc)
            {
                var expiresAt = nowUtc.Add(window);
                await connection.ExecuteAsync(new CommandDefinition(@"
UPDATE dbo.Distributed_Rate_Limit_Counters
SET CounterValue = 1,
    WindowStartedAtUtc = @NowUtc,
    ExpiresAtUtc = @ExpiresAtUtc,
    UpdatedAtUtc = @NowUtc
WHERE KeyHash = @KeyHash;",
                    new { KeyHash = keyHash, NowUtc = nowUtc, ExpiresAtUtc = expiresAt },
                    transaction,
                    cancellationToken: cancellationToken));
                snapshot = new RateLimitCounterSnapshot(1, new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)));
            }
            else
            {
                var counter = row.CounterValue + 1;
                await connection.ExecuteAsync(new CommandDefinition(@"
UPDATE dbo.Distributed_Rate_Limit_Counters
SET CounterValue = @CounterValue,
    UpdatedAtUtc = @NowUtc
WHERE KeyHash = @KeyHash;",
                    new { KeyHash = keyHash, CounterValue = counter, NowUtc = nowUtc },
                    transaction,
                    cancellationToken: cancellationToken));
                snapshot = new RateLimitCounterSnapshot(counter, new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAtUtc, DateTimeKind.Utc)));
            }

            await transaction.CommitAsync(cancellationToken);
            return snapshot;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task ClearAsync(string keyHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
DELETE FROM dbo.Distributed_Rate_Limit_Counters
WHERE KeyHash = @KeyHash;",
            new { KeyHash = keyHash },
            cancellationToken: cancellationToken));
    }

    private sealed class RateLimitCounterRow
    {
        public int CounterValue { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
    }
}
