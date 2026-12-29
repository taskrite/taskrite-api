using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>
/// Creates the R2 client on first use, so local installations need no R2 credentials. Local mode still needs them
/// to read references already committed to R2: switching back does not lose files.
/// </summary>
public sealed class DeferredR2Storage(IConfiguration configuration) : IPrivateObjectStorage, IDisposable
{
    private readonly Lazy<R2StorageProvider> _provider = new(() => new R2StorageProvider(configuration));

    public Task UploadAsync(string key, Stream content, string contentType, CancellationToken token = default)
        => _provider.Value.UploadAsync(key, content, contentType, token);

    public Task<Stream?> OpenReadAsync(string key, CancellationToken token = default)
        => _provider.Value.OpenReadAsync(key, token);

    public Task DeleteAsync(string key, CancellationToken token = default)
        => _provider.Value.DeleteAsync(key, token);

    public Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken token = default)
        => _provider.Value.GetMetadataAsync(key, token);

    public void Dispose()
    {
        if (_provider.IsValueCreated)
            _provider.Value.Dispose();
    }
}
