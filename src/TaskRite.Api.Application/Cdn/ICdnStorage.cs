namespace TaskRite.Api.Application.Cdn;

public interface ICdnStorage
{
    Task<string> SaveAsync(string module, int productId, string storedName, Func<Stream, CancellationToken, Task> writeToStreamAsync, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadAsync(string filePath, CancellationToken cancellationToken = default);
    async Task<Stream?> OpenReadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var bytes = await ReadAsync(filePath, cancellationToken);
        return bytes == null ? null : new MemoryStream(bytes, writable: false);
    }
    Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken = default);
}

