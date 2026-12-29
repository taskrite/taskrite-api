using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed class CdnObjectDeletionQueue(IConfiguration configuration) : ICdnObjectDeletionQueue
{
    private const int LongestRetryDelaySeconds = 6 * 60 * 60;

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);
    private readonly string _bucket = configuration["Storage:R2:BucketName"] ?? string.Empty;

    public async Task<CdnObjectDeletionJob?> ClaimNextAsync(TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var leaseId = Guid.NewGuid();
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        var dialect = connection.Dialect();
        // Rows that another worker is claiming are passed over.
        var job = await connection.QuerySingleOrDefaultAsync<CdnObjectDeletionJob>(new CommandDefinition($"""
            SELECT{dialect.Top("1")}JobId,FileId,ProductId,AccountId,Module,StorageProvider,BucketName,ObjectReference,AttemptCount,LeaseId
            FROM dbo.CdnObjectDeletionJobs{dialect.Hint("UPDLOCK,READPAST,ROWLOCK,READCOMMITTEDLOCK")}
            WHERE Status IN ('Pending','Retry','Processing') AND NextAttemptAtUtc<=SYSUTCDATETIME()
              AND (Status<>'Processing' OR LeaseUntilUtc<=SYSUTCDATETIME())
            ORDER BY NextAttemptAtUtc,CreatedAtUtc,JobId{dialect.Limit("1")}{dialect.ForUpdateSkipLocked()}
            """, transaction: tx, cancellationToken: cancellationToken));
        if (job is null)
            return null;

        // A job without a lease has an empty LeaseId here, which no attempt carries.
        await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.CdnObjectDeletionAttempts SET Outcome='LeaseExpired',ErrorCode='lease_expired',FinishedAtUtc=SYSUTCDATETIME()
             WHERE JobId=@JobId AND AttemptNumber=@AttemptCount AND LeaseId=@LeaseId AND Outcome='Started';
            UPDATE dbo.CdnObjectDeletionJobs SET Status='Processing',AttemptCount=AttemptCount+1,LastAttemptAtUtc=SYSUTCDATETIME(),
                LeaseId=@NewLeaseId,LeaseUntilUtc={dialect.DateAdd("second", "@LeaseSeconds", "SYSUTCDATETIME()")},UpdatedAtUtc=SYSUTCDATETIME()
             WHERE JobId=@JobId;
            INSERT INTO dbo.CdnObjectDeletionAttempts(JobId,AttemptNumber,LeaseId,Outcome,StartedAtUtc)
             VALUES(@JobId,@AttemptCount+1,@NewLeaseId,'Started',SYSUTCDATETIME());
            """, new { job.JobId, job.AttemptCount, job.LeaseId, NewLeaseId = leaseId, LeaseSeconds = Math.Clamp((int)leaseDuration.TotalSeconds, 60, 3600) },
            tx, cancellationToken: cancellationToken));
        job.AttemptCount++;
        job.LeaseId = leaseId;
        await tx.CommitAsync(cancellationToken);
        return job;
    }

    public async Task<CdnDeletionPreflight> InspectAsync(CdnObjectDeletionJob job, CancellationToken cancellationToken)
    {
        if (!CdnDeletionReferencePolicy.TryGetKey(job, _bucket, out _))
            return CdnDeletionPreflight.TargetChanged;
        // SQL Server waits for changes that are not committed yet; PostgreSQL decides on what is committed.
        var committed = _database.Dialect.Hint("READCOMMITTEDLOCK");
        var sql = $"""
            SELECT CASE
              WHEN EXISTS(SELECT 1 FROM dbo.CdnObjectDeletionLegalHolds{committed}WHERE ProductId=@ProductId AND (AccountId=@AccountId OR (AccountId IS NULL AND @AccountId IS NULL)) AND ObjectReference=@ObjectReference AND ReleasedAtUtc IS NULL) THEN 'LegalHold'
              WHEN NOT EXISTS(SELECT 1 FROM dbo.CDN_Files f{committed}LEFT JOIN dbo.Products p{committed}ON p.ID=f.Product_ID WHERE f.ID=@FileId AND f.Product_ID=@ProductId AND (p.AccountId=@AccountId OR (p.AccountId IS NULL AND @AccountId IS NULL)) AND f.Module=@Module AND f.File_Path=@ObjectReference AND f.Is_Deleted=1) THEN 'TargetChanged'
              WHEN EXISTS(SELECT 1 FROM dbo.CDN_Files{committed}WHERE ID<>@FileId AND File_Path=@ObjectReference AND Is_Deleted=0) THEN 'ActiveReference'
              WHEN EXISTS(SELECT 1 FROM dbo.PrivateStorageMigration WHERE Area='cdn' AND (NewReference=@ObjectReference OR OriginalReference=@ObjectReference)) THEN 'MigrationReference'
              ELSE 'Ready' END
            """;
        await using var connection = _database.CreateConnection();
        var result = await connection.ExecuteScalarAsync<string>(new CommandDefinition(sql, job, cancellationToken: cancellationToken));
        return result switch
        {
            "Ready" => CdnDeletionPreflight.Ready,
            "ActiveReference" => CdnDeletionPreflight.ActiveReference,
            "LegalHold" => CdnDeletionPreflight.LegalHold,
            "MigrationReference" => CdnDeletionPreflight.MigrationReference,
            _ => CdnDeletionPreflight.TargetChanged
        };
    }

    public Task CompleteAsync(CdnObjectDeletionJob job, CancellationToken cancellationToken)
        => FinishAsync(job, "Completed", null, cancellationToken);

    public Task BlockAsync(CdnObjectDeletionJob job, string reasonCode, CancellationToken cancellationToken)
        => FinishAsync(job, "Blocked", reasonCode, cancellationToken);

    public async Task RetryAsync(CdnObjectDeletionJob job, string errorCode, TimeSpan delay, int maxAttempts, CancellationToken cancellationToken)
    {
        var givesUp = job.AttemptCount >= maxAttempts;
        var outcome = givesUp ? "Failed" : "Retry";
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.CdnObjectDeletionAttempts SET Outcome=@Outcome,ErrorCode=@ErrorCode,FinishedAtUtc=SYSUTCDATETIME()
             WHERE JobId=@JobId AND AttemptNumber=@AttemptCount AND LeaseId=@LeaseId AND Outcome='Started';
            UPDATE dbo.CdnObjectDeletionJobs SET Status=@Status,LastErrorCode=@ErrorCode,
                NextAttemptAtUtc=CASE WHEN @Terminal=1 THEN NextAttemptAtUtc ELSE {connection.Dialect().DateAdd("second", "@DelaySeconds", "SYSUTCDATETIME()")} END,
                LeaseId=NULL,LeaseUntilUtc=NULL,UpdatedAtUtc=SYSUTCDATETIME(),TerminalAtUtc=CASE WHEN @Terminal=1 THEN SYSUTCDATETIME() ELSE NULL END
             WHERE JobId=@JobId AND Status='Processing' AND LeaseId=@LeaseId;
            """, new
        {
            job.JobId,
            job.AttemptCount,
            job.LeaseId,
            ErrorCode = SafeCode(errorCode),
            Outcome = outcome,
            Status = outcome,
            Terminal = givesUp ? 1 : 0,
            DelaySeconds = Math.Clamp((int)delay.TotalSeconds, 1, LongestRetryDelaySeconds)
        }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
    }

    private async Task FinishAsync(CdnObjectDeletionJob job, string outcome, string? errorCode, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CdnObjectDeletionAttempts SET Outcome=@Outcome,ErrorCode=@ErrorCode,FinishedAtUtc=SYSUTCDATETIME()
             WHERE JobId=@JobId AND AttemptNumber=@AttemptCount AND LeaseId=@LeaseId AND Outcome='Started';
            UPDATE dbo.CdnObjectDeletionJobs SET Status=@Outcome,LastErrorCode=@ErrorCode,
                LeaseId=NULL,LeaseUntilUtc=NULL,UpdatedAtUtc=SYSUTCDATETIME(),TerminalAtUtc=CASE WHEN @Outcome IN ('Completed','Blocked') THEN SYSUTCDATETIME() ELSE NULL END
             WHERE JobId=@JobId AND Status='Processing' AND LeaseId=@LeaseId;
            """, new { job.JobId, job.AttemptCount, job.LeaseId, Outcome = outcome, ErrorCode = errorCode }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
    }

    private static string SafeCode(string value) => Regex.IsMatch(value, "^[A-Za-z0-9]{1,64}$") ? value : "provider_error";
}
