using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Cdn;

namespace TaskRite.StorageMigrator;

/// <summary>Opens the original files, in every form the database refers to them.</summary>
internal sealed class MigrationSources(PrivateStorageRouter storage)
{
    private const string LogoFilePrefix = "file:v1/logos/";
    private const string AvatarUrlPrefix = "/uploads/avatars/";

    public async Task<Stream> OpenAsync(string area, string reference, CancellationToken token)
    {
        if (area == "logos" && reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return new MemoryStream(PrivateImageData.Decode(reference).Bytes, false);
        if (area == "logos" && reference.StartsWith(LogoFilePrefix, StringComparison.Ordinal))
            reference = reference[LogoFilePrefix.Length..];
        if (area == "avatars")
        {
            if (!reference.StartsWith(AvatarUrlPrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Unsupported avatar reference.");
            reference = reference[AvatarUrlPrefix.Length..];
        }
        return await storage.OpenReadAsync(area, reference, token) ?? throw new FileNotFoundException();
    }

    public static async Task<string> HashAsync(Stream content, CancellationToken token)
        => Convert.ToHexString(await SHA256.HashDataAsync(content, token)).ToLowerInvariant();
}

/// <summary>The storage router only needs the content root; this tool has no web host to take it from.</summary>
internal sealed class EnvironmentRoot(string root) : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "Production";
    public string ApplicationName { get; set; } = "StorageMigrator";
    public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
    public string ContentRootPath { get; set; } = root;
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
