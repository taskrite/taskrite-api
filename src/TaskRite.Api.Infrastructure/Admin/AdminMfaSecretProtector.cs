using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Admin;

namespace TaskRite.Api.Infrastructure.Admin;

public sealed class AdminMfaSecretProtector : IAdminMfaSecretProtector
{
    private const string Marker = "enc:v1:";
    private readonly byte[]? _encryptionKey;
    private readonly string _keyId;

    public AdminMfaSecretProtector(IConfiguration configuration)
    {
        _keyId = configuration["AdminAuth:MfaSecretProtection:EncryptionKeyId"] ?? "v1";
        if (string.IsNullOrWhiteSpace(_keyId) || _keyId.Contains(':'))
        {
            throw new InvalidOperationException("AdminAuth:MfaSecretProtection:EncryptionKeyId must be configured and cannot contain ':'.");
        }

        _encryptionKey = ReadOptionalKey(configuration["AdminAuth:MfaSecretProtection:EncryptionKey"], "AdminAuth:MfaSecretProtection:EncryptionKey", 32);
    }

    public string Protect(string plaintextSecret)
    {
        if (string.IsNullOrWhiteSpace(plaintextSecret))
        {
            throw new ArgumentException("Admin MFA secret cannot be empty.", nameof(plaintextSecret));
        }

        var encryptionKey = RequireKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(plaintextSecret.Trim());
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        using (var aes = new AesGcm(encryptionKey, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildAssociatedData(_keyId));
        }

        return $"{Marker}{_keyId}:{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(ciphertext)}:{Convert.ToBase64String(tag)}";
    }

    public string Unprotect(string storedSecret)
    {
        if (!IsProtected(storedSecret))
        {
            return storedSecret;
        }

        var parts = storedSecret.Split(':');
        if (parts.Length != 6 || !string.Equals(parts[0], "enc", StringComparison.Ordinal) || !string.Equals(parts[1], "v1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Admin MFA secret ciphertext format is invalid.");
        }

        var keyId = parts[2];
        if (!string.Equals(keyId, _keyId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Admin MFA secret key version is not available.");
        }

        var nonce = Convert.FromBase64String(parts[3]);
        var ciphertext = Convert.FromBase64String(parts[4]);
        var tag = Convert.FromBase64String(parts[5]);
        var plaintext = new byte[ciphertext.Length];
        var encryptionKey = RequireKey();

        using (var aes = new AesGcm(encryptionKey, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAssociatedData(keyId));
        }

        return Encoding.UTF8.GetString(plaintext);
    }

    public bool IsProtected(string? storedSecret)
        => !string.IsNullOrWhiteSpace(storedSecret)
           && storedSecret.StartsWith(Marker, StringComparison.Ordinal);

    private static byte[] BuildAssociatedData(string keyId)
        => Encoding.UTF8.GetBytes($"TaskRite.AdminMfaTotpSecret|key:{keyId}");

    private byte[] RequireKey()
        => _encryptionKey ?? throw new InvalidOperationException("AdminAuth:MfaSecretProtection:EncryptionKey is required to protect encrypted admin MFA secrets.");

    private static byte[]? ReadOptionalKey(string? configuredValue, string name, int expectedBytes)
    {
        if (string.IsNullOrWhiteSpace(configuredValue))
        {
            return null;
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuredValue.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"{name} must be a base64-encoded {expectedBytes * 8}-bit key.", ex);
        }

        if (key.Length != expectedBytes)
        {
            throw new InvalidOperationException($"{name} must be {expectedBytes} bytes.");
        }

        return key;
    }
}
