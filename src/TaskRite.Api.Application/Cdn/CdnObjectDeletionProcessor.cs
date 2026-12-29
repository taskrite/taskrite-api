using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Cdn;

/// <summary>Deletes one queued R2 object after checking its target; anything doubtful is held for an operator.</summary>
public sealed class CdnObjectDeletionProcessor(
    ICdnObjectDeletionQueue queue,
    IPrivateObjectStorage storage,
    IConfiguration configuration,
    ILogger<CdnObjectDeletionProcessor> logger)
{
    public const int DefaultMaxAttempts = 12;
    public const int LeaseMinutes = 5;

    private const int LongestRetryDelaySeconds = 6 * 60 * 60;
    private const int FirstRetryDelaySeconds = 15;

    /// <summary>Returns false when no job was due.</summary>
    public async Task<bool> ProcessOneAsync(CancellationToken cancellationToken = default)
    {
        var job = await queue.ClaimNextAsync(TimeSpan.FromMinutes(LeaseMinutes), cancellationToken);
        if (job is null)
            return false;

        var bucket = configuration["Storage:R2:BucketName"] ?? string.Empty;
        if (!CdnDeletionReferencePolicy.TryGetKey(job, bucket, out var key))
        {
            await queue.BlockAsync(job, "invalid_target", cancellationToken);
            logger.LogError("CDN object deletion blocked by target validation. JobId={JobId} ProductId={ProductId} FileId={FileId}", job.JobId, job.ProductId, job.FileId);
            return true;
        }

        var preflight = await queue.InspectAsync(job, cancellationToken);
        if (preflight != CdnDeletionPreflight.Ready)
        {
            var reason = HoldReason(preflight);
            await queue.BlockAsync(job, reason, cancellationToken);
            logger.LogWarning("CDN object deletion held for operator review. JobId={JobId} ProductId={ProductId} FileId={FileId} Reason={Reason}", job.JobId, job.ProductId, job.FileId, reason);
            return true;
        }

        try
        {
            await storage.DeleteAsync(key, cancellationToken);
            await queue.CompleteAsync(job, cancellationToken);
            logger.LogInformation("CDN object deletion completed. JobId={JobId} ProductId={ProductId} FileId={FileId} Attempt={Attempt}", job.JobId, job.ProductId, job.FileId, job.AttemptCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var delay = RetryDelay(job.AttemptCount);
            await queue.RetryAsync(job, error.GetType().Name, delay, MaxAttempts(), cancellationToken);
            logger.LogWarning("CDN object deletion attempt failed. JobId={JobId} ProductId={ProductId} FileId={FileId} Attempt={Attempt} FailureType={FailureType} RetryDelaySeconds={RetryDelaySeconds}", job.JobId, job.ProductId, job.FileId, job.AttemptCount, FailureCode.Of(error), delay.TotalSeconds);
        }
        return true;
    }

    /// <summary>15 seconds, doubled with every attempt, up to a few hours.</summary>
    public static TimeSpan RetryDelay(int attempt)
    {
        var doublings = Math.Clamp(attempt - 1, 0, 10);
        return TimeSpan.FromSeconds(Math.Min(LongestRetryDelaySeconds, FirstRetryDelaySeconds * Math.Pow(2, doublings)));
    }

    private int MaxAttempts()
        => int.TryParse(configuration["Storage:R2Deletion:MaxAttempts"], out var configured) ? Math.Clamp(configured, 1, 100) : DefaultMaxAttempts;

    private static string HoldReason(CdnDeletionPreflight preflight) => preflight switch
    {
        CdnDeletionPreflight.ActiveReference => "active_reference",
        CdnDeletionPreflight.LegalHold => "legal_hold",
        CdnDeletionPreflight.MigrationReference => "migration_reference",
        _ => "target_changed"
    };
}
