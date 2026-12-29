using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.Application.Admin.Models;

namespace TaskRite.Api.Application.Admin;

public sealed class AdminTotpService : IAdminMfaService
{
    private const int StepSeconds = 30;
    private const int CodeDigits = 6;
    private readonly IAdminMfaSecretProtector _secretProtector;

    public AdminTotpService(IAdminMfaSecretProtector secretProtector)
    {
        _secretProtector = secretProtector;
    }

    public bool IsConfigured(SystemAdminRecord admin)
        => admin.MfaEnabled && !string.IsNullOrWhiteSpace(admin.MfaSecretProtected);

    public bool VerifyTotp(SystemAdminRecord admin, string? code)
    {
        if (!IsConfigured(admin) || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalizedCode = new string(code.Where(char.IsDigit).ToArray());
        if (normalizedCode.Length != CodeDigits)
        {
            return false;
        }

        var secret = _secretProtector.Unprotect(admin.MfaSecretProtected!);
        var secretBytes = DecodeBase32(secret);
        var currentStep = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / StepSeconds;

        for (var offset = -1; offset <= 1; offset++)
        {
            if (CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(normalizedCode),
                    Encoding.ASCII.GetBytes(GenerateCode(secretBytes, currentStep + offset))))
            {
                return true;
            }
        }

        return false;
    }

    private static string GenerateCode(byte[] secret, long timestep)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(timestep & 0xff);
            timestep >>= 8;
        }

        using var hmac = new HMACSHA1(secret);
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0f;
        var binary =
            ((hash[offset] & 0x7f) << 24)
            | ((hash[offset + 1] & 0xff) << 16)
            | ((hash[offset + 2] & 0xff) << 8)
            | (hash[offset + 3] & 0xff);

        var otp = binary % 1_000_000; // CodeDigits decimal digits
        return otp.ToString("D6");
    }

    private static byte[] DecodeBase32(string value)
    {
        var normalized = value.Trim().Replace(" ", "", StringComparison.Ordinal).TrimEnd('=').ToUpperInvariant();
        if (normalized.Length == 0)
        {
            throw new InvalidOperationException("Admin MFA secret is empty.");
        }

        var bytes = new List<byte>();
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var c in normalized)
        {
            var val = c switch
            {
                >= 'A' and <= 'Z' => c - 'A',
                >= '2' and <= '7' => c - '2' + 26,
                _ => throw new InvalidOperationException("Admin MFA secret must be base32.")
            };

            buffer = (buffer << 5) | val;
            bitsLeft += 5;

            if (bitsLeft >= 8)
            {
                bytes.Add((byte)((buffer >> (bitsLeft - 8)) & 0xff));
                bitsLeft -= 8;
            }
        }

        return bytes.ToArray();
    }
}
