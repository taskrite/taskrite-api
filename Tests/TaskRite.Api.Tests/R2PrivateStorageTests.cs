using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Products;
using Xunit;
using Xunit.Abstractions;

namespace TaskRite.Api.Tests;

[CollectionDefinition("R2Sequential", DisableParallelization = true)]
public sealed class R2Sequential { }

[Collection("R2Sequential")]
public sealed class R2PrivateStorageTests(ITestOutputHelper output) : IDisposable
{
    private readonly string temporary = Path.Combine(Path.GetTempPath(), "taskrite-r2-tests-" + Guid.NewGuid().ToString("N"));

    private IConfiguration Config(string provider = "Local") => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["FileStorage:RootPath"] = temporary,
        ["Storage:Provider"] = provider
    }).Build();

    private PrivateStorageRouter Router(IPrivateObjectStorage remote, string provider = "Local") => new(Config(provider), new TestEnvironment(temporary), remote);
    private static byte[] Png => [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
    private static string Image => "data:image/png;base64," + Convert.ToBase64String(Png);

    [Fact]
    public async Task Sdk_put_is_private_conditional_seekable_and_R2_compatible()
    {
        using var sdk = new FakeS3();
        using var store = new R2StorageProvider(sdk, "test-private-files");
        using var input = new MemoryStream(Png);
        await store.UploadAsync("v1/logos/9/abc.png", input, "image/png");
        Assert.NotNull(sdk.Put);
        Assert.Equal("*", sdk.Put.IfNoneMatch);
        Assert.True(sdk.Put.DisablePayloadSigning);
        Assert.True(sdk.Put.DisableDefaultChecksumValidation);
        Assert.False(sdk.Put.UseChunkEncoding);
        Assert.False(sdk.Put.AutoCloseStream);
        Assert.Equal("private, no-store", sdk.Put.Headers.CacheControl);
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData("http://account.r2.cloudflarestorage.com")]
    [InlineData("https://example.invalid")]
    [InlineData("https://00000000000000000000000000000000.r2.cloudflarestorage.com/?secret=value")]
    public void Endpoint_validation_rejects_public_custom_or_unsafe_endpoints_without_echoing_values(string endpoint)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:R2:Endpoint"] = endpoint }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => new R2StorageProvider(config));
        Assert.DoesNotContain(endpoint, error.Message);
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("v1/cdn/../../secret")]
    [InlineData("v1/avatars//x")]
    [InlineData("v1/logos/9/file?token=x")]
    [InlineData("v1/cdn/9/%2e%2e/x")]
    [InlineData("https://example.invalid/file")]
    public async Task Invalid_object_keys_never_reach_the_transport(string key)
    {
        using var sdk = new FakeS3();
        using var store = new R2StorageProvider(sdk, "test-private-files");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.OpenReadAsync(key));
        Assert.Equal(0, sdk.GetCount);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task R2_failures_are_not_treated_as_missing_or_local_fallback(int status)
    {
        using var sdk = new FakeS3 { Failure = (HttpStatusCode)status };
        using var store = new R2StorageProvider(sdk, "test-private-files");
        await Assert.ThrowsAsync<AmazonS3Exception>(() => store.OpenReadAsync("v1/cdn/tasks/9/test.txt"));
        await Assert.ThrowsAsync<AmazonS3Exception>(() => store.GetMetadataAsync("v1/cdn/tasks/9/test.txt"));
    }

    [Fact]
    public async Task Only_404_returns_missing_and_stream_disposal_releases_response()
    {
        using var sdk = new FakeS3 { Failure = HttpStatusCode.NotFound };
        using var store = new R2StorageProvider(sdk, "test-private-files");
        Assert.Null(await store.OpenReadAsync("v1/logos/9/test.png"));
        Assert.Null(await store.GetMetadataAsync("v1/logos/9/test.png"));
        sdk.Failure = null;
        var stream = await store.OpenReadAsync("v1/logos/9/test.png");
        Assert.NotNull(stream);
        Assert.False(stream.CanSeek);
        await stream.DisposeAsync();
        Assert.True(sdk.Body.Disposed);
    }

    [Fact]
    public async Task Local_default_needs_no_credentials_and_reads_legacy_after_R2_cutover_and_Local_rollback()
    {
        var remote = new FakeObjects();
        var local = Router(remote);
        var legacy = await local.SaveAsync("cdn", "tasks/9/legacy.txt", (s, t) => s.WriteAsync("old"u8.ToArray(), t).AsTask(), "text/plain", 50, default);
        var cutover = Router(remote, "R2");
        await using (var old = await cutover.OpenReadAsync("cdn", legacy, default))
            Assert.Equal("old", await new StreamReader(old!).ReadToEndAsync());
        var reference = await cutover.SaveAsync("cdn", "tasks/9/new.txt", (s, t) => s.WriteAsync("new"u8.ToArray(), t).AsTask(), "text/plain", 50, default);
        Assert.StartsWith("r2:", reference);
        await using var newer = await local.OpenReadAsync("cdn", reference, default);
        Assert.Equal("new", await new StreamReader(newer!).ReadToEndAsync());
        await local.DeleteAsync("cdn", reference, default);
        Assert.Null(await cutover.OpenReadAsync("cdn", reference, default));
        Assert.True(File.Exists(Path.Combine(temporary, "uploads/tasks/9/legacy.txt")));
    }

    [Fact]
    public async Task Bounded_partial_upload_and_cancellation_never_commit_objects()
    {
        var objects = new FakeObjects();
        var router = Router(objects, "R2");
        await Assert.ThrowsAsync<IOException>(() => router.SaveAsync("cdn", "tasks/9/a.txt", async (s, t) => { await s.WriteAsync(new byte[11], t); }, "text/plain", 10, default));
        await Assert.ThrowsAsync<IOException>(() => router.SaveAsync("cdn", "tasks/9/b.txt", (_, _) => throw new IOException("partial"), "text/plain", 10, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.SaveAsync(
            "cdn",
            "tasks/9/c.txt",
            (s, t) => s.WriteAsync(new byte[5], t).AsTask(),
            "text/plain",
            10,
            cancelled.Token));
        Assert.Equal(0, objects.PutCount);
    }

    [Fact]
    public async Task Area_mismatch_and_traversal_are_rejected_before_read()
    {
        var objects = new FakeObjects();
        var router = Router(objects);
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.OpenReadAsync("cdn", "r2:v1/avatars/user.png", default));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await router.OpenReadAsync("cdn", "../secret", default));
        Assert.Equal(0, objects.ReadCount);
    }

    [Fact]
    public async Task Migration_retries_are_idempotent_and_verify_actual_content_not_ETag()
    {
        var objects = new FakeObjects();
        var migration = new PrivateStorageMigrationEngine(objects);
        var first = await migration.CopyAndVerifyAsync("cdn", "31", new MemoryStream(Png), ".png");
        var second = await migration.CopyAndVerifyAsync("cdn", "31", new MemoryStream(Png), ".png");
        Assert.Equal(first, second);
        Assert.Equal(1, objects.PutCount);
        Assert.Equal(0, objects.DeleteCount);
        objects.Corrupt = true;
        await Assert.ThrowsAsync<IOException>(() => migration.VerifyAsync("cdn", first));
    }

    [Fact]
    public async Task Missing_or_wrong_size_migration_copy_cannot_pass_verification()
    {
        var objects = new FakeObjects();
        var migration = new PrivateStorageMigrationEngine(objects);
        await Assert.ThrowsAsync<IOException>(() => migration.VerifyAsync("cdn", new("r2:v1/cdn/migration/31/missing.png", 5, "none")));
    }

    [Fact]
    public async Task Concurrent_copy_of_identical_content_uses_one_immutable_object()
    {
        var objects = new FakeObjects();
        var engine = new PrivateStorageMigrationEngine(objects);
        var copies = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => engine.CopyAndVerifyAsync("cdn", "31", new MemoryStream(Png), ".png")));
        Assert.All(copies, c => Assert.Equal(copies[0], c));
        Assert.Equal(1, objects.PutCount);
        Assert.Equal(0, objects.DeleteCount);
    }

    [Fact]
    public async Task Missing_R2_object_does_not_reveal_a_same_named_legacy_local_copy()
    {
        var objects = new FakeObjects();
        var local = Router(objects);
        await local.SaveAsync("cdn", "tasks/9/same.txt", (s, t) => s.WriteAsync("stale"u8.ToArray(), t).AsTask(), "text/plain", 50, default);
        Assert.Null(await local.OpenReadAsync("cdn", "r2:v1/cdn/tasks/9/same.txt", default));
    }

    [Fact]
    public async Task Logo_upload_rejects_foreign_keys_bad_MIME_and_oversize_but_preserves_current_reference()
    {
        var objects = new FakeObjects();
        var storage = new ProductLogoStorage(Router(objects, "R2"));
        var current = await storage.SaveAsync(9, Image, null, default);
        Assert.StartsWith("r2:v1/logos/9/", current);
        Assert.Equal(current, await storage.SaveAsync(9, PrivateImageData.LogoUrl(9, current), current, default));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.SaveAsync(10, current, null, default));
        Assert.Null(await storage.OpenReadAsync(10, current!, default));
        Assert.Throws<ArgumentException>(() => PrivateImageData.Decode("data:image/svg+xml;base64," + Convert.ToBase64String("<svg/>"u8.ToArray())));
        Assert.Throws<ArgumentException>(() => PrivateImageData.Decode("data:image/png;base64," + new string('A', 1_500_000)));
        Assert.Throws<ArgumentException>(() => PrivateImageData.Decode("data:image/png;base64,aGVsbG8="));
    }

    [Fact]
    public async Task Logo_and_avatar_controllers_authorize_every_read_and_never_use_a_known_URL_as_permission()
    {
        var repository = new FakeImages();
        var objects = new FakeObjects();
        var router = Router(objects);
        var user = new FakeUser();
        var logo = new ProductLogoController(repository, user, new ProductLogoStorage(router)) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        repository.Allow = true;
        var first = Assert.IsType<FileStreamResult>(await logo.Get(9, default));
        await first.FileStream.DisposeAsync();
        repository.Allow = false;
        Assert.IsType<NotFoundResult>(await logo.Get(9, default)); // revoke / deleted / cross-tenant policy denial
        user.Authenticated = false;
        Assert.IsType<UnauthorizedResult>(await logo.Get(9, default));
        Assert.Equal(2, repository.ProductChecks);
        user.Authenticated = true;
        var avatar = new PrivateAvatarController(repository, user, router) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<NotFoundResult>(await avatar.Get("user-7-" + new string('a', 32) + ".png", default));
        Assert.Equal(1, repository.AvatarChecks);
        Assert.IsType<NotFoundResult>(await avatar.Get("../escape", default));
        Assert.Equal(1, repository.AvatarChecks);
        Assert.Equal("private, no-store", logo.Response.Headers.CacheControl);
        Assert.Equal("nosniff", avatar.Response.Headers.XContentTypeOptions);
        Assert.Equal(0, objects.ReadCount);
    }

    [Fact]
    public async Task Large_local_upload_and_download_are_streams_with_bounded_allocations()
    {
        var objects = new FakeObjects();
        var router = Router(objects);
        var buffer = new byte[65536];
        var before = GC.GetTotalAllocatedBytes(true);
        var reference = await router.SaveAsync("cdn", "tasks/9/large.txt", async (s, t) =>
        {
            for (var i = 0; i < 256; i++)
                await s.WriteAsync(buffer, t);
        }, "text/plain", 16 * 1024 * 1024, default);
        await using var read = await router.OpenReadAsync("cdn", reference, default);
        Assert.IsType<FileStream>(read);
        await read!.CopyToAsync(Stream.Null);
        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        output.WriteLine(
            "TR_R2_MEMORY "
                + JsonSerializer.Serialize(new { fileBytes = 16 * 1024 * 1024, allocatedBytes = allocated, transport = "local streaming, synthetic; not production R2" }));
        Assert.True(allocated < 8 * 1024 * 1024, $"Whole-file allocation regression: {allocated}");
    }

    [Fact]
    public void Product_payload_size_comparison_is_synthetic_and_contains_no_Base64_after_projection()
    {
        var raw = "data:image/png;base64," + new string('A', 101_732);
        foreach (var count in new[] { 1, 10, 100 })
        {
            ProductListResponseDto Envelope(bool inline) => new()
            {
                products = Enumerable.Range(1, count).Select(id => new ProductSummaryDto
                {
                    id = id,
                    name = "Product " + id,
                    managerUserId = 7,
                    Manager_UserName = "Synthetic",
                    Status = true,
                    accountId = 1,
                    accountName = "Fixture",
                    accountSlug = "fixture",
                    accountStatus = "active",
                    deploymentType = "SaaS",
                    productImageUrl = inline ? raw : PrivateImageData.LogoUrl(id, raw)
                }).ToList(),
                total = count,
                page = 1,
                pageSize = 100
            };
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var before = JsonSerializer.SerializeToUtf8Bytes(Envelope(true), json);
            var after = JsonSerializer.SerializeToUtf8Bytes(Envelope(false), json);
            Assert.DoesNotContain("data:image", Encoding.UTF8.GetString(after));
            Assert.True(after.Length < before.Length / 100);
            output.WriteLine(
                "TR_R2_PAYLOAD "
                    + JsonSerializer.Serialize(new
                    {
                        products = count,
                        beforeBytes = before.Length,
                        afterBytes = after.Length,
                        fixtureLogoCharacters = raw.Length,
                        evidence = "synthetic JSON; not live API response"
                    }));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(temporary))
            Directory.Delete(temporary, true);
    }

    private sealed class FakeUser : ICurrentUserService
    {
        public bool Authenticated = true;
        public int UserId => 7;
        public bool IsAuthenticated => Authenticated;
    }

    private sealed class FakeImages : IPrivateImageRepository
    {
        public bool Allow;
        public int ProductChecks, AvatarChecks;

        public Task<AuthorizedPrivateImage?> ProductLogoAsync(int p, int u, CancellationToken t)
        {
            ProductChecks++;
            return Task.FromResult<AuthorizedPrivateImage?>(Allow ? new(Image, "logo.png") : null);
        }

        public Task<AuthorizedPrivateImage?> AvatarAsync(string p, int u, CancellationToken t)
        {
            AvatarChecks++;
            return Task.FromResult<AuthorizedPrivateImage?>(null);
        }
    }

    private sealed class FakeObjects : IPrivateObjectStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> data = [];
        public int PutCount, ReadCount, DeleteCount;
        public bool Corrupt;

        public async Task UploadAsync(string key, Stream source, string mime, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            using var m = new MemoryStream();
            await source.CopyToAsync(m, token);
            if (!data.TryAdd(key, m.ToArray()))
                throw new AmazonS3Exception("Synthetic conditional conflict") { StatusCode = HttpStatusCode.PreconditionFailed };
            Interlocked.Increment(ref PutCount);
        }

        public Task<Stream?> OpenReadAsync(string key, CancellationToken token = default)
        {
            ReadCount++;
            return Task.FromResult<Stream?>(data.TryGetValue(key, out var b) ? new MemoryStream(Corrupt ? new byte[b.Length] : b, false) : null);
        }

        public Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken token = default)
            => Task.FromResult<PrivateObjectMetadata?>(data.TryGetValue(key, out var b) ? new(b.Length, "image/png", "same-opaque-etag") : null);

        public Task DeleteAsync(string key, CancellationToken token = default)
        {
            DeleteCount++;
            data.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingStream : MemoryStream
    {
        public bool Disposed;

        protected override void Dispose(bool d)
        {
            Disposed = true;
            base.Dispose(d);
        }
    }

    [Fact]
    public async Task Delete_is_idempotent_for_missing_R2_object_and_propagates_other_failures()
    {
        const string key = "v1/cdn/tasks/9/0123456789abcdef0123456789abcdef.txt";
        using var missing = new FakeS3 { Failure = HttpStatusCode.NotFound };
        using var store = new R2StorageProvider(missing, "test-private-files");
        await store.DeleteAsync(key);
        using var failed = new FakeS3 { Failure = HttpStatusCode.ServiceUnavailable };
        using var other = new R2StorageProvider(failed, "test-private-files");
        await Assert.ThrowsAsync<AmazonS3Exception>(() => other.DeleteAsync(key));
    }

    private sealed class FakeS3()
        : AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config { ServiceURL = "https://example.invalid", AuthenticationRegion = "auto" })
    {
        public PutObjectRequest? Put;
        public int GetCount;
        public int DeleteCount;
        public string? DeletedKey;
        public HttpStatusCode? Failure;
        public TrackingStream Body = new();

        private void Fail()
        {
            if (Failure.HasValue)
                throw new AmazonS3Exception("Synthetic transport error") { StatusCode = Failure.Value };
        }

        public override Task<PutObjectResponse> PutObjectAsync(PutObjectRequest request, CancellationToken token = default)
        {
            Fail();
            Put = request;
            return Task.FromResult(new PutObjectResponse());
        }

        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken token = default)
        {
            GetCount++;
            Fail();
            return Task.FromResult(new GetObjectResponse { ResponseStream = Body, ContentLength = Body.Length });
        }

        public override Task<GetObjectMetadataResponse> GetObjectMetadataAsync(GetObjectMetadataRequest request, CancellationToken token = default)
        {
            Fail();
            return Task.FromResult(new GetObjectMetadataResponse { ContentLength = Body.Length });
        }

        public override Task<DeleteObjectResponse> DeleteObjectAsync(DeleteObjectRequest request, CancellationToken token = default)
        {
            Fail();
            DeleteCount++;
            DeletedKey = request.Key;
            return Task.FromResult(new DeleteObjectResponse());
        }
    }

    private sealed class TestEnvironment(string root) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "R2Tests";
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public string ContentRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
