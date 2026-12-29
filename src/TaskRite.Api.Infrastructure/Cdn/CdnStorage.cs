using TaskRite.Api.Application.Cdn;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>Files of the CDN modules in the "cdn" area of the private storage, stored as module/product/name.</summary>
public sealed class CdnStorage : ICdnStorage
{
    private const string Area = "cdn";

    private readonly PrivateStorageRouter _router;

    public CdnStorage(PrivateStorageRouter router)
    {
        _router = router;
    }

    public async Task<string> SaveAsync(string module, int productId, string storedName, Func<Stream, CancellationToken, Task> writeToStreamAsync, CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || !CdnModules.All.Contains(module))
            throw new InvalidOperationException("Invalid upload destination.");
        if (Path.GetFileName(storedName) != storedName || storedName.Contains('/') || storedName.Contains('\\'))
            throw new InvalidOperationException("Invalid file name.");

        return await _router.SaveAsync(Area, $"{module}/{productId}/{storedName}", writeToStreamAsync, "application/octet-stream", CdnUploadPolicy.MaximumFileBytes, cancellationToken);
    }

    public async Task<byte[]?> ReadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using var input = await OpenReadAsync(filePath, cancellationToken);
        if (input == null)
            return null;
        using var output = new MemoryStream();
        await input.CopyToAsync(output, cancellationToken);
        return output.ToArray();
    }

    public Task<Stream?> OpenReadAsync(string filePath, CancellationToken cancellationToken = default)
        => _router.OpenReadAsync(Area, filePath, cancellationToken);

    public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken = default)
        => _router.DeleteAsync(Area, filePath, cancellationToken);
}
