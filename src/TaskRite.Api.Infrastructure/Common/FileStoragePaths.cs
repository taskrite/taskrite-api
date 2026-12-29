using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Infrastructure.Common;

/// <summary>Physical paths only; application services retain ownership and authorization.</summary>
public sealed class FileStoragePaths
{
    public string Root { get; }
    public string CdnRoot => Resolve(Root, "uploads");
    public string AvatarRoot => Resolve(Root, "wwwroot/uploads/avatars");

    public FileStoragePaths(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configured = configuration["FileStorage:RootPath"];
        var enabled = !string.IsNullOrWhiteSpace(configured);
        if (enabled && !Path.IsPathRooted(configured!))
            throw new InvalidOperationException("FileStorage:RootPath must be an absolute persistent directory.");
        // Existing deployments persist /app/uploads and /app/wwwroot/uploads directly.
        // Keeping ContentRoot as the default preserves that supported mount contract.
        Root = Path.GetFullPath(enabled ? configured! : environment.ContentRootPath);
    }

    public static string Resolve(string root, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith('/') || normalized.Contains(':')
            || normalized.Split('/').Any(p => p is ".." or "." or ""))
            throw new InvalidOperationException("Invalid storage reference.");
        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(fullRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(fullRoot, full))
            throw new InvalidOperationException("Path outside storage root.");
        var part = fullRoot;
        foreach (var segment in Path.GetRelativePath(fullRoot, full).Split(Path.DirectorySeparatorChar))
        {
            part = Path.Combine(part, segment);
            if ((File.Exists(part) || Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Storage references cannot traverse symbolic links.");
        }
        return full;
    }

    private static bool IsWithin(string root, string full) => full.StartsWith(
        root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static async Task WriteNewAsync(string fullPath, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".upload";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await write(stream, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporary, fullPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
