namespace TaskRite.Api.Application.Cdn;

public sealed class CdnObjectDeletionJob
{
    public Guid JobId { get; set; }
    public int FileId { get; set; }
    public int ProductId { get; set; }
    public int? AccountId { get; set; }
    public string Module { get; set; } = string.Empty;
    public string StorageProvider { get; set; } = string.Empty;
    public string BucketName { get; set; } = string.Empty;
    public string ObjectReference { get; set; } = string.Empty;
    public int AttemptCount { get; set; }
    public Guid LeaseId { get; set; }
}

public enum CdnDeletionPreflight
{
    Ready,
    ActiveReference,
    LegalHold,
    MigrationReference,
    TargetChanged
}

public interface ICdnObjectDeletionQueue
{
    Task<CdnObjectDeletionJob?> ClaimNextAsync(TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<CdnDeletionPreflight> InspectAsync(CdnObjectDeletionJob job, CancellationToken cancellationToken);
    Task CompleteAsync(CdnObjectDeletionJob job, CancellationToken cancellationToken);
    Task BlockAsync(CdnObjectDeletionJob job, string reasonCode, CancellationToken cancellationToken);
    Task RetryAsync(CdnObjectDeletionJob job, string errorCode, TimeSpan delay, int maxAttempts, CancellationToken cancellationToken);
}
