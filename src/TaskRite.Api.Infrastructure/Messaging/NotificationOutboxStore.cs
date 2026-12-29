using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>
/// Writes notifications in the transaction of the change that caused them, and leases them to the dispatcher.
/// A lease can only be finished by its holder, in its generation, before it expires.
/// </summary>
public sealed class NotificationOutboxStore(IConfiguration configuration) : INotificationOutboxQueue
{
    private const int MaxBatch = 32;
    private static readonly TimeSpan EventLockTimeout = TimeSpan.FromSeconds(5);

    private const string LeaseIsHeld = @"
            WHERE EventId=@EventId AND AccountId=@AccountId AND ProductId=@ProductId
            AND State=1 AND LeaseOwner=@LeaseToken AND LeaseGeneration=@LeaseGeneration AND LeaseUntil>SYSUTCDATETIME()";

    public static bool Enabled(IConfiguration configuration) => NotificationOutboxContract.Flag(configuration[NotificationOutboxContract.ProducerFlag]);

    public static bool DispatcherEnabled(IConfiguration configuration) => NotificationOutboxContract.Flag(configuration[NotificationOutboxContract.DispatcherFlag]);

    public async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var connection = (TaskRiteDatabase.Find(configuration, "Default") ?? throw new NotificationOutboxUnavailableException()).CreateConnection();
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Adding the same event again does nothing; the same event with other content is refused.</summary>
    public static async Task AppendAsync(DbConnection connection, DbTransaction transaction, NotificationOutboxScope scope, CreateNotificationMessage message, CancellationToken ct = default)
    {
        if (transaction.Connection != connection || connection.State != ConnectionState.Open)
            throw new NotificationOutboxUnavailableException();

        var dialect = connection.Dialect();
        await NotificationOutboxSchema.RequireAsync(connection, transaction, ct);
        var accountOwnsProduct = await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Products{dialect.Hint("HOLDLOCK")}
            WHERE ID=@ProductId AND AccountId=@AccountId{dialect.ForShare()}) THEN 1 ELSE 0 END AS bit)", scope, transaction, ct));
        if (!accountOwnsProduct)
            throw new NotificationOutboxUnavailableException();

        var canonical = NotificationOutboxContract.Canonical(message, scope);
        var payload = JsonSerializer.Serialize(canonical);
        var payloadHash = NotificationOutboxContract.PayloadHash(canonical);
        var row = new
        {
            canonical.MessageId,
            Key = NotificationOutboxContract.Identity(scope),
            scope.AccountId,
            scope.ProductId,
            scope.EventType,
            scope.AggregateId,
            scope.OperationId,
            Payload = payload,
            Hash = payloadHash
        };

        // The row may not exist yet, so the event itself is locked: a parallel retry waits and then finds the row.
        if (!await transaction.LockAsync($"TaskRite:NotificationOutbox:{canonical.MessageId:N}", EventLockTimeout, ct))
            throw new NotificationOutboxUnavailableException();
        var storedHash = await connection.QuerySingleOrDefaultAsync<byte[]>(NotificationOutboxSql.Command(
            $"SELECT PayloadHash FROM dbo.NotificationOutboxV1{dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE EventId=@MessageId{dialect.ForShare()}", row, transaction, ct));
        if (storedHash is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(storedHash, payloadHash) || !await IsStoredUnchangedAsync(connection, transaction, row, ct))
                throw new NotificationOutboxUnavailableException();
            return;
        }

        await connection.ExecuteAsync(NotificationOutboxSql.Command(@"
            INSERT INTO dbo.NotificationOutboxV1(EventId,DedupKey,EventType,SchemaVersion,AccountId,ProductId,AggregateId,OperationId,Payload,PayloadHash,CreatedAt,AvailableAt,State,AttemptCount,LeaseOwner,LeaseUntil,LeaseGeneration,LastErrorCode,CompletedAt,CorrelationId)
            VALUES(@MessageId,@Key,@EventType,1,@AccountId,@ProductId,@AggregateId,@OperationId,@Payload,@Hash,SYSUTCDATETIME(),SYSUTCDATETIME(),0,0,NULL,NULL,0,NULL,NULL,@MessageId)", row, transaction, ct));
    }

    private static async Task<bool> IsStoredUnchangedAsync(DbConnection connection, DbTransaction transaction, object row, CancellationToken ct)
        => await connection.ExecuteScalarAsync<int>(NotificationOutboxSql.Command(@"
            SELECT COUNT(*) FROM dbo.NotificationOutboxV1
            WHERE EventId=@MessageId AND DedupKey=@Key AND AccountId=@AccountId AND ProductId=@ProductId
            AND EventType=@EventType AND AggregateId=@AggregateId AND OperationId=@OperationId AND SchemaVersion=1
            AND Payload COLLATE Latin1_General_100_BIN2=@Payload COLLATE Latin1_General_100_BIN2", row, transaction, ct)) == 1;

    // Both databases pass over rows that another dispatcher is claiming. The texts differ as a whole: SQL Server
    // updates through a CTE, PostgreSQL locks the rows in one and joins it.
    private const string OutOfAttempts = "(State=0 OR (State=1 AND LeaseUntil<SYSUTCDATETIME())) AND AttemptCount>=@budget";
    private const string Due = "AttemptCount<@budget AND ((State=0 AND AvailableAt<=SYSUTCDATETIME()) OR (State=1 AND LeaseUntil<SYSUTCDATETIME()))";

    // SQL Server only: UPDATE TOP with READPAST.
    private const string SqlServerGiveUp = $@"
            UPDATE TOP(@batch) dbo.NotificationOutboxV1 WITH(UPDLOCK,READPAST,READCOMMITTEDLOCK)
            SET State=3,LastErrorCode='attempt_budget',LeaseOwner=NULL,LeaseUntil=NULL
            WHERE {OutOfAttempts}";

    private const string PostgreSqlGiveUp = $@"
            WITH spent AS MATERIALIZED (SELECT EventId AS SpentId FROM dbo.NotificationOutboxV1
            WHERE {OutOfAttempts} LIMIT @batch FOR UPDATE SKIP LOCKED)
            UPDATE dbo.NotificationOutboxV1 SET State=3,LastErrorCode='attempt_budget',LeaseOwner=NULL,LeaseUntil=NULL
            FROM spent WHERE EventId=spent.SpentId";

    // SQL Server only: UPDATE through a CTE with READPAST.
    private const string SqlServerClaim = $@"
            WITH due AS(SELECT TOP(@batch) * FROM dbo.NotificationOutboxV1 WITH(UPDLOCK,READPAST,READCOMMITTEDLOCK)
            WHERE {Due}
            ORDER BY AvailableAt,CreatedAt)
            UPDATE due SET State=1,AttemptCount=AttemptCount+1,LeaseOwner=NEWID(),LeaseUntil=DATEADD(second,60,SYSUTCDATETIME()),LeaseGeneration=LeaseGeneration+1
            OUTPUT INSERTED.EventId,INSERTED.LeaseOwner AS LeaseToken,INSERTED.LeaseGeneration,INSERTED.AttemptCount,INSERTED.AccountId,INSERTED.ProductId,INSERTED.EventType,INSERTED.SchemaVersion,INSERTED.AggregateId,INSERTED.OperationId,INSERTED.Payload,INSERTED.PayloadHash";

    private const string PostgreSqlClaim = $@"
            WITH due AS MATERIALIZED (SELECT EventId AS DueId FROM dbo.NotificationOutboxV1
            WHERE {Due}
            ORDER BY AvailableAt,CreatedAt LIMIT @batch FOR UPDATE SKIP LOCKED)
            UPDATE dbo.NotificationOutboxV1 SET State=1,AttemptCount=AttemptCount+1,LeaseOwner=NEWID(),LeaseUntil=SYSUTCDATETIME()+INTERVAL '60 seconds',LeaseGeneration=LeaseGeneration+1
            FROM due WHERE EventId=due.DueId
            RETURNING EventId,LeaseOwner AS LeaseToken,LeaseGeneration,AttemptCount,AccountId,ProductId,EventType,SchemaVersion,AggregateId,OperationId,Payload,PayloadHash";

    public async Task<IReadOnlyList<NotificationOutboxLease>> ClaimAsync(int batch, CancellationToken ct)
    {
        if (batch is < 1 or > MaxBatch)
            throw new ArgumentOutOfRangeException(nameof(batch));

        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await NotificationOutboxSchema.RequireAsync(connection, transaction, ct);

        var limits = new { batch, budget = NotificationOutboxContract.AttemptBudget };
        var postgreSql = connection.Dialect().Provider == DatabaseProvider.PostgreSql;
        await connection.ExecuteAsync(NotificationOutboxSql.Command(postgreSql ? PostgreSqlGiveUp : SqlServerGiveUp, limits, transaction, ct));
        var leases = (await connection.QueryAsync<NotificationOutboxLease>(NotificationOutboxSql.Command(
            postgreSql ? PostgreSqlClaim : SqlServerClaim, limits, transaction, ct))).ToArray();

        await transaction.CommitAsync(ct);
        return leases;
    }

    public async Task<bool> CompleteAsync(NotificationOutboxLease lease, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        return await connection.ExecuteAsync(NotificationOutboxSql.Command(@"
            UPDATE dbo.NotificationOutboxV1
            SET State=2,CompletedAt=SYSUTCDATETIME(),LeaseOwner=NULL,LeaseUntil=NULL,LastErrorCode=NULL" + LeaseIsHeld, lease, null, ct)) == 1;
    }

    public async Task<bool> RetryAsync(NotificationOutboxLease lease, string errorCode, bool permanent, CancellationToken ct)
    {
        if (errorCode is not ("payload_contract" or "consumer_contract" or "delivery_or_ack_unknown"))
            throw new ArgumentOutOfRangeException(nameof(errorCode));

        var isFinal = permanent || lease.AttemptCount >= NotificationOutboxContract.AttemptBudget;
        await using var connection = await OpenAsync(ct);
        return await connection.ExecuteAsync(NotificationOutboxSql.Command($@"
            UPDATE dbo.NotificationOutboxV1
            SET State=@state,AvailableAt={connection.Dialect().DateAdd("second", "@delay", "SYSUTCDATETIME()")},LastErrorCode=@errorCode,LeaseOwner=NULL,LeaseUntil=NULL" + LeaseIsHeld,
            new
            {
                lease.EventId,
                lease.AccountId,
                lease.ProductId,
                lease.LeaseToken,
                lease.LeaseGeneration,
                state = (int)(isFinal ? NotificationOutboxState.NeedsReview : NotificationOutboxState.Pending),
                delay = (int)NotificationOutboxContract.Backoff(lease.AttemptCount).TotalSeconds,
                errorCode
            }, null, ct)) == 1;
    }
}
