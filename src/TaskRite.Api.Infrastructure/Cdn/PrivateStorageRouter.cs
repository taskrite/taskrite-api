using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Common;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>
/// Sends private files to the local folder or to R2. The configured provider decides new writes only: an R2
/// reference always requires R2, also after switching back to Local, so an R2 error or 404 is never answered
/// with a stale local copy.
/// </summary>
public sealed class PrivateStorageRouter
{
    private const int ReadBufferSize = 81920;

    private readonly IConfiguration _configuration;
    private readonly FileStoragePaths _paths;
    private readonly IPrivateObjectStorage _remote;

    public PrivateStorageRouter(IConfiguration configuration, IWebHostEnvironment environment, IPrivateObjectStorage remote)
    {
        _configuration = configuration;
        _paths = new(configuration, environment);
        _remote = remote;
        if (!new[] { "Local", "R2" }.Contains(configuration["Storage:Provider"] ?? "Local", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Storage:Provider must be Local or R2.");
    }

    public bool WritesR2 => string.Equals(_configuration["Storage:Provider"], "R2", StringComparison.OrdinalIgnoreCase);

    public string Root(string area) => area switch
    {
        "cdn" => _paths.CdnRoot,
        "avatars" => _paths.AvatarRoot,
        "logos" => FileStoragePaths.Resolve(_paths.Root, "uploads/product-logos"),
        _ => throw new InvalidOperationException("Invalid storage area.")
    };

    public static string RemoteKey(string area, string reference)
    {
        if (!reference.StartsWith($"r2:v1/{area}/", StringComparison.Ordinal))
            throw new InvalidOperationException("Storage area mismatch.");
        return PrivateObjectKey.Validate(PrivateObjectKey.FromReference(reference));
    }

    /// <summary>Stores new content and returns the reference to keep in the database.</summary>
    public async Task<string> SaveAsync(string area, string relativePath, Func<Stream, CancellationToken, Task> write, string mimeType, long maxBytes, CancellationToken token)
    {
        // Resolving first also rejects an unsafe path when the file goes to R2.
        var localPath = FileStoragePaths.Resolve(Root(area), relativePath);
        if (WritesR2)
            return await SaveRemoteAsync(area, relativePath, write, mimeType, maxBytes, token);

        await FileStoragePaths.WriteNewAsync(localPath, (stream, cancellation) => WriteBoundedAsync(stream, write, maxBytes, cancellation), token);
        return relativePath;
    }

    public Task<Stream?> OpenReadAsync(string area, string reference, CancellationToken token)
    {
        if (PrivateObjectKey.IsReference(reference))
            return _remote.OpenReadAsync(RemoteKey(area, reference), token);

        var path = FileStoragePaths.Resolve(Root(area), reference);
        return Task.FromResult<Stream?>(File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ReadBufferSize, FileOptions.Asynchronous)
            : null);
    }

    public Task DeleteAsync(string area, string reference, CancellationToken token)
    {
        if (PrivateObjectKey.IsReference(reference))
            return _remote.DeleteAsync(RemoteKey(area, reference), token);

        var path = FileStoragePaths.Resolve(Root(area), reference);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    private async Task<string> SaveRemoteAsync(string area, string relativePath, Func<Stream, CancellationToken, Task> write, string mimeType, long maxBytes, CancellationToken token)
    {
        var key = PrivateObjectKey.Validate($"v1/{area}/{relativePath.Replace('\\', '/')}");
        // Disk spool preserves callback Length/seek semantics and permits SDK retries without
        // buffering a whole attachment in RAM. Temporary files are private and never web-served.
        await using var spool = PrivateTemporaryFile.Open("taskrite-r2-");
        await WriteBoundedAsync(spool, write, maxBytes, token);
        await spool.FlushAsync(token);
        spool.Position = 0;
        await _remote.UploadAsync(key, spool, mimeType, token);
        return PrivateObjectKey.ToReference(key);
    }

    private static async Task WriteBoundedAsync(Stream target, Func<Stream, CancellationToken, Task> write, long maxBytes, CancellationToken token)
    {
        await using var bounded = new BoundedWriteStream(target, maxBytes);
        await write(bounded, token);
    }
}
