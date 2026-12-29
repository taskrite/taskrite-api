using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Cdn;
namespace TaskRite.Api.Infrastructure.Products;

public sealed class ProductLogoStorage(PrivateStorageRouter storage)
{
    public Task DeleteNewAsync(string value, CancellationToken token) => value.StartsWith("file:v1/logos/", StringComparison.Ordinal)
        ? storage.DeleteAsync("logos", value[14..], token) : storage.DeleteAsync("logos", value, token);
    public async Task<string?> SaveAsync(int id, string? input, string? current, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        if (input == current || input == PrivateImageData.LogoUrl(id, current))
            return current;
        // Never accept caller-provided object keys or URLs as a storage reference.
        var image = PrivateImageData.Decode(input);
        var path = await storage.SaveAsync("logos", $"{id}/{Guid.NewGuid():N}{image.Extension}",
            (s, ct) => s.WriteAsync(image.Bytes, ct).AsTask(), image.Mime, PrivateImageData.MaximumLogoBytes, token);
        return path.StartsWith("r2:", StringComparison.Ordinal) ? path : "file:v1/logos/" + path;
    }
    public Task<Stream?> OpenReadAsync(int id, string value, CancellationToken token)
    {
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var image = PrivateImageData.Decode(value);
            return Task.FromResult<Stream?>(new MemoryStream(image.Bytes, false));
        }
        if (value.StartsWith($"file:v1/logos/{id}/", StringComparison.Ordinal))
            return storage.OpenReadAsync("logos", value[14..], token);
        if (value.StartsWith($"r2:v1/logos/{id}/", StringComparison.Ordinal) || value.StartsWith($"r2:v1/logos/migration/{id}/", StringComparison.Ordinal))
            return storage.OpenReadAsync("logos", value, token);
        // Legacy arbitrary URLs are not fetched server-side (SSRF).
        return Task.FromResult<Stream?>(null);
    }
}
