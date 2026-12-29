using TaskRite.Api.Application.Cdn.Models;

namespace TaskRite.Api.Application.Cdn;

/// <summary>What may be uploaded: size, file types, and content that matches the claimed type.</summary>
public static class CdnUploadPolicy
{
    /// <summary>50 MiB, the largest file the private storage accepts whatever the plan allows.</summary>
    public const long MaximumFileBytes = 52_428_800;

    private const int ShortestSignature = 4;

    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/gif",
        "image/webp",
        "application/pdf",
        "text/plain",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".pdf", ".txt", ".docx", ".xlsx"
    };

    /// <summary>The first problem with the upload's metadata as text for the user; null when it is acceptable.</summary>
    public static string? FindProblem(CdnUploadRequest request)
    {
        if (request.ProductId <= 0)
            return "Product ID is required";
        if (!CdnModules.IsCdnApiModule(request.Module))
            return "Invalid module name";
        if (string.IsNullOrWhiteSpace(request.OriginalName))
            return "File name is required";
        if (request.FileSize <= 0)
            return "No file selected";
        if (!AllowedExtensions.Contains(Path.GetExtension(request.OriginalName).ToLowerInvariant()))
            return "Unsupported file extension";
        return AllowedMimeTypes.Contains(request.MimeType) ? null : "Invalid file type";
    }

    /// <summary>Compares the first bytes of the file with its extension. Plain text has no signature.</summary>
    public static bool IsFileSignatureValid(string extension, byte[] headerBytes)
    {
        if (extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            return true;
        if (headerBytes.Length < ShortestSignature)
            return false;

        ReadOnlySpan<byte> header = headerBytes;
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
            ".png" => header.Length >= 8 && header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }),
            ".gif" => header.Length >= 6 && header.StartsWith("GIF"u8),
            ".webp" => header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8),
            ".pdf" => header.StartsWith("%PDF"u8),
            // Office documents are zip archives.
            ".docx" or ".xlsx" => header.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
            _ => false
        };
    }
}
