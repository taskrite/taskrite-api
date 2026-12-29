using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabTokenProtector : IGitLabTokenProtector
{
    private const string FormatPrefix = "enc:v3:";
    private const byte ProtectionVersion = 3;
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly byte[] _encryptionKey;
    private readonly string _keyId;
    private readonly Dictionary<string, byte[]> _readKeys = new(StringComparer.Ordinal);

    public GitLabTokenProtector(IConfiguration configuration)
    {
        _keyId = configuration["GitLab:TokenProtection:EncryptionKeyId"] ?? "v1";
        if (string.IsNullOrWhiteSpace(_keyId) || _keyId.Contains(':'))
        {
            throw new InvalidOperationException("GitLab:TokenProtection:EncryptionKeyId must be configured and cannot contain ':'.");
        }

        _encryptionKey = ReadKey(configuration["GitLab:TokenProtection:EncryptionKey"], "GitLab:TokenProtection:EncryptionKey");
        _readKeys.Add(_keyId, _encryptionKey);
        foreach (var previous in configuration.GetSection("GitLab:TokenProtection:PreviousKeys").GetChildren())
        {
            if (previous.Key.Contains(':') || !_readKeys.TryAdd(previous.Key, ReadKey(previous.Value, "GitLab previous encryption key")))
                throw new InvalidOperationException("GitLab previous encryption key identifier is invalid or duplicated.");
        }
    }

    /// <summary>Encrypts the token for one connection: it cannot be decrypted for another product, address or record.</summary>
    public string Protect(string plaintextToken, int productId, int integrationId, string baseUrl)
    {
        var associatedData = AssociatedData(_keyId, productId, integrationId, baseUrl);
        if (string.IsNullOrWhiteSpace(plaintextToken))
            throw new ArgumentException("GitLab personal access token cannot be empty.", nameof(plaintextToken));

        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var plaintext = Encoding.UTF8.GetBytes(plaintextToken.Trim());
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];

        try
        {
            using var aes = new AesGcm(_encryptionKey, TagBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        return $"{FormatPrefix}{_keyId}:{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(ciphertext)}:{Convert.ToBase64String(tag)}";
    }

    public string Unprotect(string storedToken, int productId, int integrationId, string baseUrl, byte? protectionVersion)
    {
        if (protectionVersion != ProtectionVersion || !IsProtected(storedToken))
            throw new InvalidOperationException("Only record-bound v3 GitLab credentials are supported.");

        RequireRecord(productId, integrationId, baseUrl);
        // enc : v3 : key id : nonce : ciphertext : tag
        var parts = storedToken.Split(':');
        if (parts.Length != 6)
            throw new InvalidOperationException("GitLab token ciphertext format is invalid.");

        var keyId = parts[2];
        if (!_readKeys.TryGetValue(keyId, out var readKey))
            throw new InvalidOperationException("GitLab token key version is not available.");

        var nonce = Convert.FromBase64String(parts[3]);
        var ciphertext = Convert.FromBase64String(parts[4]);
        var tag = Convert.FromBase64String(parts[5]);
        var plaintext = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(readKey, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData(keyId, productId, integrationId, baseUrl));
            return Encoding.UTF8.GetString(plaintext);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public bool IsCurrent(string storedToken) => storedToken.StartsWith($"{FormatPrefix}{_keyId}:", StringComparison.Ordinal);

    public bool IsProtected(string? storedToken) => HasProtectedFormat(storedToken);

    /// <summary>Checks only the format, so it needs no key.</summary>
    internal static bool HasProtectedFormat(string? storedToken)
        => !string.IsNullOrWhiteSpace(storedToken) && storedToken.StartsWith(FormatPrefix, StringComparison.Ordinal);

    private static byte[] AssociatedData(string keyId, int productId, int integrationId, string baseUrl)
    {
        var origin = RequireRecord(productId, integrationId, baseUrl);
        return Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"TaskRite.GitLabPersonalAccessToken|v3|key:{keyId}|product:{productId}|origin:{origin.Scheme.ToLowerInvariant()}://{origin.IdnHost.ToLowerInvariant()}:{origin.Port}|integration:{integrationId}"));
    }

    private static Uri RequireRecord(int productId, int integrationId, string baseUrl)
    {
        if (integrationId <= 0)
            throw new InvalidOperationException("GitLab integration context is required.");
        if (productId <= 0 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var origin) || !string.IsNullOrEmpty(origin.UserInfo))
            throw new InvalidOperationException("GitLab credential context is invalid.");
        return origin;
    }

    private static byte[] ReadKey(string? configuredValue, string name)
    {
        if (string.IsNullOrWhiteSpace(configuredValue))
        {
            throw new InvalidOperationException($"{name} is required and must be supplied from a secret store or environment variable.");
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuredValue.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"{name} must be a base64-encoded {KeyBytes * 8}-bit key.", ex);
        }

        if (key.Length != KeyBytes)
        {
            throw new InvalidOperationException($"{name} must be {KeyBytes} bytes.");
        }

        return key;
    }
}
