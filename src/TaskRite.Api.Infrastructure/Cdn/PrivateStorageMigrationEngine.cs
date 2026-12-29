using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Amazon.S3;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Common;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed record VerifiedObjectCopy(string Reference, long Size, string Sha256);

/// <summary>
/// Copies files to R2 under a name made from their content and reads every copy back to prove it. Nothing is ever
/// deleted, neither the source nor the copy.
/// </summary>
public sealed class PrivateStorageMigrationEngine(IPrivateObjectStorage remote)
{
    private const int CopyBufferSize = 81920;

    public async Task<VerifiedObjectCopy> CopyAndVerifyAsync(string area, string entityId, Stream source, string extension, CancellationToken token = default)
    {
        if (!Regex.IsMatch(entityId, @"^[a-zA-Z0-9-]{1,64}$") || !Regex.IsMatch(extension, @"^\.[a-z0-9]{1,8}$"))
            throw new InvalidOperationException("Invalid migration identity.");

        await using var spool = PrivateTemporaryFile.Open("taskrite-r2-copy-");
        await CopyBoundedAsync(source, spool, token);
        spool.Position = 0;
        var hash = await HashAsync(spool, token);
        spool.Position = 0;

        var key = PrivateObjectKey.Validate($"v1/{area}/migration/{entityId}/{hash}{extension}");
        await UploadIfMissingAsync(key, spool, PrivateImageData.MimeForName(extension), token);

        var copy = new VerifiedObjectCopy(PrivateObjectKey.ToReference(key), spool.Length, hash);
        await VerifyAsync(area, copy, token);
        return copy;
    }

    /// <summary>Throws unless the stored object has exactly the recorded size and content.</summary>
    public async Task VerifyAsync(string area, VerifiedObjectCopy copy, CancellationToken token = default)
    {
        var key = PrivateStorageRouter.RemoteKey(area, copy.Reference);
        var metadata = await remote.GetMetadataAsync(key, token);
        if (metadata == null || metadata.Length != copy.Size)
            throw new IOException("Private object size verification failed.");

        await using var content = await remote.OpenReadAsync(key, token) ?? throw new IOException("Private object missing.");
        if (await HashAsync(content, token) != copy.Sha256)
            throw new IOException("Private object hash verification failed.");
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, CancellationToken token)
    {
        var buffer = new byte[CopyBufferSize];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token)) > 0)
        {
            total += read;
            if (total > CdnUploadPolicy.MaximumFileBytes)
                throw new IOException("Migration object exceeds the existing 50 MiB upload limit.");
            await target.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    private async Task UploadIfMissingAsync(string key, Stream content, string mimeType, CancellationToken token)
    {
        if (await remote.GetMetadataAsync(key, token) != null)
            return;
        try
        {
            await remote.UploadAsync(key, content, mimeType, token);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            // Another identical copy won. The caller verifies it.
        }
    }

    private static async Task<string> HashAsync(Stream content, CancellationToken token)
        => Convert.ToHexString(await SHA256.HashDataAsync(content, token)).ToLowerInvariant();
}
