using System.Security.Cryptography;

namespace TaskRite.Api.Application.Security;

public static class UrlSafeToken
{
    /// <summary>A cryptographically random token (base64url, no padding) that can be used in a link.</summary>
    public static string Generate(int byteCount)
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteCount)).Replace("/", "_").Replace("+", "-").Replace("=", "");
}
