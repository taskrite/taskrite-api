using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Checkout;

namespace TaskRite.Api.Infrastructure.Checkout;

public sealed class TaxIdentifierProtectionService : ITaxIdentifierProtectionService
{
    private readonly byte[] _encryptionKey;
    private readonly byte[] _lookupKey;
    private readonly string _keyId;

    public TaxIdentifierProtectionService(IConfiguration configuration)
    {
        _keyId = configuration["Checkout:TaxIdentifier:EncryptionKeyId"] ?? "v1";
        _encryptionKey = ReadKey(configuration["Checkout:TaxIdentifier:EncryptionKey"], "Checkout:TaxIdentifier:EncryptionKey", 32);
        _lookupKey = ReadKey(configuration["Checkout:TaxIdentifier:LookupKey"], "Checkout:TaxIdentifier:LookupKey", 32);
        if (_encryptionKey.SequenceEqual(_lookupKey))
        {
            throw new InvalidOperationException("Tax identifier encryption and lookup keys must be different.");
        }
    }

    public ProtectedTaxIdentifier Protect(string taxNumber, string taxNumberType, int accountId)
    {
        var normalizedType = NormalizeType(taxNumberType);
        var normalized = Normalize(taxNumber);
        if (!Validate(normalized, normalizedType))
            throw new InvalidOperationException("Invalid tax identifier.");

        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(normalized);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var aad = BuildAssociatedData(accountId, normalizedType, _keyId);

        using (var aes = new AesGcm(_encryptionKey, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        }

        return new ProtectedTaxIdentifier(
            ciphertext,
            nonce,
            tag,
            ComputeLookupHash(normalized, normalizedType),
            normalized[^Math.Min(4, normalized.Length)..],
            normalizedType,
            _keyId);
    }

    public string DecryptForAuthorizedUse(ProtectedTaxIdentifier protectedIdentifier, int accountId)
    {
        if (!string.Equals(protectedIdentifier.EncryptionKeyId, _keyId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Tax identifier key version is not available.");
        }

        var plaintext = new byte[protectedIdentifier.Ciphertext.Length];
        var aad = BuildAssociatedData(accountId, NormalizeType(protectedIdentifier.TaxNumberType), protectedIdentifier.EncryptionKeyId);
        using (var aes = new AesGcm(_encryptionKey, 16))
        {
            aes.Decrypt(protectedIdentifier.Nonce, protectedIdentifier.Ciphertext, protectedIdentifier.AuthTag, plaintext, aad);
        }

        return Encoding.UTF8.GetString(plaintext);
    }

    private static string Normalize(string value) => string.Concat(value.Where(char.IsDigit));

    public bool Validate(string taxNumber, string taxNumberType)
    {
        var normalized = Normalize(taxNumber);
        return NormalizeType(taxNumberType) switch
        {
            "tckn" => IsValidTckn(normalized),
            "vkn" => IsValidVkn(normalized),
            _ => false
        };
    }

    private byte[] ComputeLookupHash(string normalizedTaxNumber, string taxNumberType)
    {
        var input = Encoding.UTF8.GetBytes($"taskrite-tax-id|{NormalizeType(taxNumberType)}|{normalizedTaxNumber}");
        using var hmac = new HMACSHA256(_lookupKey);
        return hmac.ComputeHash(input);
    }

    private static byte[] BuildAssociatedData(int accountId, string taxNumberType, string keyId)
    {
        return Encoding.UTF8.GetBytes($"TaskRite.BillingProfile|account:{accountId}|type:{taxNumberType}|key:{keyId}");
    }

    private static string NormalizeType(string value) => value.Trim().ToLowerInvariant();

    private static bool IsValidTckn(string digits)
    {
        if (digits.Length != 11 || digits[0] == '0' || digits.Any(ch => !char.IsDigit(ch)))
            return false;
        var numbers = digits.Select(ch => ch - '0').ToArray();
        var odd = numbers[0] + numbers[2] + numbers[4] + numbers[6] + numbers[8];
        var even = numbers[1] + numbers[3] + numbers[5] + numbers[7];
        var tenth = ((odd * 7 - even) % 10 + 10) % 10;
        var eleventh = numbers.Take(10).Sum() % 10;
        return numbers[9] == tenth && numbers[10] == eleventh;
    }

    private static bool IsValidVkn(string digits)
    {
        if (digits.Length != 10 || digits.Any(ch => !char.IsDigit(ch)))
            return false;
        var numbers = digits.Select(ch => ch - '0').ToArray();
        var total = 0;
        for (var i = 0; i < 9; i++)
        {
            var value = (numbers[i] + 9 - i) % 10;
            var weighted = (value * (int)Math.Pow(2, 9 - i)) % 9;
            total += value != 0 && weighted == 0 ? 9 : weighted;
        }
        var check = (10 - total % 10) % 10;
        return check == numbers[9];
    }

    private static byte[] ReadKey(string? configuredValue, string name, int expectedBytes)
    {
        if (string.IsNullOrWhiteSpace(configuredValue))
            throw new InvalidOperationException($"{name} is required and must be supplied from a secret store or environment variable.");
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
            throw new InvalidOperationException($"{name} must be {expectedBytes} bytes.");
        return key;
    }
}
