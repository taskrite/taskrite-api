using System.Net;
using System.Text.RegularExpressions;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>The private Cloudflare R2 bucket, through its S3 API.</summary>
public sealed class R2StorageProvider : IPrivateObjectStorage, IDisposable
{
    private static readonly TimeSpan DownloadDeadline = TimeSpan.FromMinutes(2);

    private readonly IAmazonS3 _client;
    private readonly string _bucket;
    private readonly bool _ownsClient;

    public R2StorageProvider(IConfiguration configuration)
    {
        var section = configuration.GetSection("Storage:R2");
        var endpoint = ParseEndpoint(section["Endpoint"] ?? "");
        _bucket = ValidateBucket(section["BucketName"] ?? "");
        var accessKeyId = section["AccessKeyId"];
        var secretAccessKey = section["SecretAccessKey"];
        if (string.IsNullOrWhiteSpace(accessKeyId) || string.IsNullOrWhiteSpace(secretAccessKey))
            throw new InvalidOperationException("R2 backend credentials are not configured.");

        _client = new AmazonS3Client(new BasicAWSCredentials(accessKeyId, secretAccessKey), new AmazonS3Config
        {
            ServiceURL = endpoint.GetLeftPart(UriPartial.Authority),
            AuthenticationRegion = "auto",
            ForcePathStyle = true,
            MaxErrorRetry = 2,
            Timeout = TimeSpan.FromSeconds(60),
            UseHttp = false
        });
        _ownsClient = true;
    }

    /// <summary>Injectable transport for isolated tests; no network or environment credentials are needed.</summary>
    public R2StorageProvider(IAmazonS3 client, string bucket)
    {
        _client = client;
        _bucket = ValidateBucket(bucket);
    }

    public async Task UploadAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        PrivateObjectKey.Validate(key);
        if (!content.CanSeek)
            throw new InvalidOperationException("R2 upload requires a bounded seekable staging stream.");

        // Immutable random/content-addressed key; conditional PUT prevents accidental overwrite.
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false,
            DisablePayloadSigning = true,
            DisableDefaultChecksumValidation = true,
            IfNoneMatch = "*",
            Headers = { CacheControl = "private, no-store" }
        }, cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        PrivateObjectKey.Validate(key);
        // The deadline also covers reading the content, so the returned stream owns it.
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(DownloadDeadline);
        try
        {
            var response = await _client.GetObjectAsync(new GetObjectRequest { BucketName = _bucket, Key = key }, deadline.Token);
            return new ResponseStream(response, deadline);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            deadline.Dispose();
            return null;
        }
        catch
        {
            deadline.Dispose();
            throw;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        PrivateObjectKey.Validate(key);
        try
        {
            await _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = key }, cancellationToken);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            // Idempotent delete: already absent is complete.
        }
    }

    public async Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken cancellationToken = default)
    {
        PrivateObjectKey.Validate(key);
        try
        {
            var metadata = await _client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _bucket, Key = key }, cancellationToken);
            return new PrivateObjectMetadata(metadata.ContentLength, metadata.Headers.ContentType ?? "application/octet-stream", metadata.ETag);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
            _client.Dispose();
    }

    /// <summary>No arbitrary hosts, query parameters, custom domains, HTTP or implicit AWS credentials.</summary>
    private static Uri ParseEndpoint(string endpoint)
    {
        var isPrivateR2Endpoint = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            && uri.Scheme == "https"
            && uri.IsDefaultPort
            && uri.AbsolutePath == "/"
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0
            && uri.UserInfo.Length == 0
            && Regex.IsMatch(uri.Host, @"^[a-f0-9]{32}(\.(eu|fedramp))?\.r2\.cloudflarestorage\.com$");
        return isPrivateR2Endpoint ? uri! : throw new InvalidOperationException("Storage:R2:Endpoint must be the private R2 S3 endpoint.");
    }

    private static string ValidateBucket(string bucket)
        => PrivateObjectKey.IsBucketName(bucket) ? bucket : throw new InvalidOperationException("Invalid private storage bucket.");

    /// <summary>Read-only content of an R2 object. Reads stop at the download deadline; disposing releases the connection.</summary>
    private sealed class ResponseStream(GetObjectResponse response, CancellationTokenSource deadline) : Stream
    {
        private Stream Inner => response.ResponseStream;

        public override bool CanRead => Inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => response.ContentLength;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            return await Inner.ReadAsync(buffer, linked.Token);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                response.Dispose();
                deadline.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
