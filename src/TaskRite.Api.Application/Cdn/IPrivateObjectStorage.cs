namespace TaskRite.Api.Application.Cdn;

/// <summary>Object storage by internal key. Callers must authorize the owning entity before using it.</summary>
public interface IPrivateObjectStorage
{
    Task UploadAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
    Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken cancellationToken = default);
}

public sealed record PrivateObjectMetadata(long Length, string ContentType, string? ETag);
