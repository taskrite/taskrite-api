using System.Security.Cryptography;
using System.Text;

namespace TaskRite.Api.Application.Cdn;

public static class PrivateImageData
{
    public const int MaximumLogoBytes = 1_048_576;

    /// <summary>Longest accepted text before the comma of a data URL.</summary>
    private const int MaximumDataUrlHeader = 40;

    public static string Revision(string value) => Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));

    public static string LogoUrl(int productId, string? value) => string.IsNullOrEmpty(value) ? "" : $"/api/products/{productId}/logo?revision={Revision(value)}";

    /// <summary>Decodes a base64 data URL and checks its size and content.</summary>
    public static (byte[] Bytes, string Mime, string Extension) Decode(string value, int maximum = MaximumLogoBytes)
    {
        var comma = value.IndexOf(',');
        if (comma < 0 || comma > MaximumDataUrlHeader || !value[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) || value.Length > maximum * 4L / 3 + 128)
            throw new ArgumentException("Invalid or oversized image.");
        var mime = value["data:".Length..comma].Split(';')[0].ToLowerInvariant();
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid image.");

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value[(comma + 1)..]);
        }
        catch (FormatException)
        {
            throw new ArgumentException("Invalid image.");
        }
        if (bytes.Length == 0 || bytes.Length > maximum)
            throw new ArgumentException("Invalid image size.");
        return Validate(bytes, mime);
    }

    /// <summary>Accepts only images whose first bytes match the claimed type.</summary>
    public static (byte[] Bytes, string Mime, string Extension) Validate(byte[] bytes, string mime)
    {
        var extension = mime switch
        {
            "image/png" when bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => ".png",
            "image/jpeg" when bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255 => ".jpg",
            "image/gif" when bytes.Length >= 6 && (bytes.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || bytes.AsSpan(0, 6).SequenceEqual("GIF89a"u8)) => ".gif",
            "image/webp" when bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8) => ".webp",
            _ => throw new ArgumentException("Unsupported image signature or MIME.")
        };
        return (bytes, mime, extension);
    }

    public static string MimeForName(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };
}
