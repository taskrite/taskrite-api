using System.Security.Cryptography;
using System.Text;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// The secret in a customer's portal link. It is shown once when created; the database only stores its hash.
/// </summary>
public static class CustomerPortalAccessKey
{
    private const int KeyBytes = 24;

    public static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyBytes)).ToLowerInvariant();

    public static string Hash(string accessKey) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accessKey)));
}
