using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Cdn;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CdnDeletionSafetyTests
{
    private const string Bucket = "taskrite-private";

    private static CdnObjectDeletionJob Job(string reference = "r2:v1/cdn/tasks/17/0123456789abcdef0123456789abcdef.pdf") => new()
    {
        JobId = Guid.NewGuid(),
        FileId = 42,
        ProductId = 17,
        Module = "tasks",
        StorageProvider = "R2",
        BucketName = Bucket,
        ObjectReference = reference,
        AttemptCount = 1,
        LeaseId = Guid.NewGuid()
    };

    [Fact]
    public void Reference_policy_accepts_only_exact_product_module_or_file_migration_key()
    {
        Assert.True(CdnDeletionReferencePolicy.TryGetKey(Job(), Bucket, out var key));
        Assert.Equal("v1/cdn/tasks/17/0123456789abcdef0123456789abcdef.pdf", key);
        Assert.True(CdnDeletionReferencePolicy.TryGetKey(Job("r2:v1/cdn/migration/42/0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.pdf"), Bucket, out _));
    }

    [Theory]
    [InlineData("r2:v1/cdn/tasks/18/0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("r2:v1/cdn/tickets/17/0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("r2:v1/avatars/17/0123456789abcdef0123456789abcdef.pdf")]
    [InlineData("r2:v1/cdn/tasks/17/../secret.pdf")]
    [InlineData("https://public.example/object")]
    public void Reference_policy_rejects_wrong_scope_area_or_key(string reference)
        => Assert.False(CdnDeletionReferencePolicy.TryGetKey(Job(reference), Bucket, out _));

    [Fact]
    public void Reference_policy_rejects_wrong_bucket_and_non_R2_provider()
    {
        var job = Job();
        Assert.False(CdnDeletionReferencePolicy.TryGetKey(job, "other-bucket", out _));
        job.StorageProvider = "Local";
        Assert.False(CdnDeletionReferencePolicy.TryGetKey(job, Bucket, out _));
    }

    [Fact]
    public async Task Processor_checks_hold_before_deleting_and_records_block()
    {
        var queue = new FakeQueue(Job()) { Preflight = CdnDeletionPreflight.LegalHold };
        var storage = new FakeStorage();
        var processor = Processor(queue, storage);
        Assert.True(await processor.ProcessOneAsync());
        Assert.Equal(0, storage.Deletes);
        Assert.Equal("legal_hold", queue.BlockReason);
    }

    [Theory]
    [InlineData(CdnDeletionPreflight.ActiveReference, "active_reference")]
    [InlineData(CdnDeletionPreflight.MigrationReference, "migration_reference")]
    [InlineData(CdnDeletionPreflight.TargetChanged, "target_changed")]
    public async Task Processor_blocks_reference_or_target_findings_before_storage(CdnDeletionPreflight state, string reason)
    {
        var queue = new FakeQueue(Job()) { Preflight = state };
        var storage = new FakeStorage();
        await Processor(queue, storage).ProcessOneAsync();
        Assert.Equal(0, storage.Deletes);
        Assert.Equal(reason, queue.BlockReason);
    }

    [Fact]
    public async Task Processor_retries_transient_storage_failure_then_completes_idempotently()
    {
        var queue = new FakeQueue(Job());
        var storage = new FakeStorage { Failure = new IOException("synthetic") };
        var processor = Processor(queue, storage);
        Assert.True(await processor.ProcessOneAsync());
        Assert.Equal(1, queue.RetryCount);
        Assert.Equal(0, queue.Completed);
        storage.Failure = null;
        queue.Job.AttemptCount = 2;
        Assert.True(await processor.ProcessOneAsync());
        Assert.Equal(1, queue.Completed);
        Assert.Equal(2, storage.Deletes);
    }

    [Fact]
    public async Task Processor_blocks_a_wrong_tenant_key_before_storage_access()
    {
        var job = Job();
        job.AttemptCount = 12;
        job.ObjectReference = "r2:v1/cdn/tasks/99/0123456789abcdef0123456789abcdef.pdf";
        var queue = new FakeQueue(job);
        var storage = new FakeStorage { Failure = new IOException("synthetic") };
        var processor = Processor(queue, storage);
        await processor.ProcessOneAsync();
        Assert.Equal(0, storage.Deletes);
        Assert.Equal("invalid_target", queue.BlockReason);
    }

    [Fact]
    public async Task Processor_records_retry_exhaustion()
    {
        var job = Job();
        job.AttemptCount = CdnObjectDeletionProcessor.DefaultMaxAttempts;
        var queue = new FakeQueue(job);
        var storage = new FakeStorage { Failure = new IOException("synthetic") };
        await Processor(queue, storage).ProcessOneAsync();
        Assert.True(queue.Failed);
        Assert.Equal(1, queue.RetryCount);
    }

    [Fact]
    public void Retry_backoff_is_bounded_and_increases()
    {
        Assert.True(CdnObjectDeletionProcessor.RetryDelay(2) > CdnObjectDeletionProcessor.RetryDelay(1));
        Assert.True(CdnObjectDeletionProcessor.RetryDelay(100) <= TimeSpan.FromHours(6));
    }

    private static CdnObjectDeletionProcessor Processor(FakeQueue queue, FakeStorage storage)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { { "Storage:R2:BucketName", Bucket } }).Build();
        return new(queue, storage, config, NullLogger<CdnObjectDeletionProcessor>.Instance);
    }

    private sealed class FakeQueue(CdnObjectDeletionJob job) : ICdnObjectDeletionQueue
    {
        public CdnObjectDeletionJob Job = job;
        public CdnDeletionPreflight Preflight = CdnDeletionPreflight.Ready;
        public string? BlockReason;
        public int RetryCount;
        public int Completed;
        public bool Failed;
        public Task<CdnObjectDeletionJob?> ClaimNextAsync(TimeSpan leaseDuration, CancellationToken cancellationToken) => Task.FromResult<CdnObjectDeletionJob?>(Job);
        public Task<CdnDeletionPreflight> InspectAsync(CdnObjectDeletionJob value, CancellationToken cancellationToken) => Task.FromResult(Preflight);

        public Task CompleteAsync(CdnObjectDeletionJob value, CancellationToken cancellationToken)
        {
            Completed++;
            return Task.CompletedTask;
        }

        public Task BlockAsync(CdnObjectDeletionJob value, string reasonCode, CancellationToken cancellationToken)
        {
            BlockReason = reasonCode;
            return Task.CompletedTask;
        }

        public Task RetryAsync(CdnObjectDeletionJob value, string errorCode, TimeSpan delay, int maxAttempts, CancellationToken cancellationToken)
        {
            RetryCount++;
            Failed = value.AttemptCount >= maxAttempts;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStorage : IPrivateObjectStorage
    {
        public int Deletes;
        public Exception? Failure;
        public Task UploadAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        {
            Deletes++;
            if (Failure != null)
                throw Failure;
            return Task.CompletedTask;
        }

        public Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<PrivateObjectMetadata?>(null);
    }
}
