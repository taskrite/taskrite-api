using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Auth;

// There is deliberately no plaintext, SHA-only, encryption or development-key fallback.
public sealed class LoginOtpProtection
{
    public const string Purpose = "login";
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    public string ActiveKeyId { get; }
    public int MaxAttempts { get; }
    public LoginOtpProtection(IConfiguration configuration)
    {
        var section = configuration.GetSection("Auth:LoginOtp");
        ActiveKeyId = section["ActiveKeyId"] ?? "";
        MaxAttempts = ReadBounded(configuration, "MaxAttempts", 5, 1, 10);
        _ = Ttl(configuration);
        if (!KeyId(ActiveKeyId))
            throw InvalidConfiguration();
        try
        {
            foreach (var item in section.GetSection("Keys").GetChildren())
            {
                var key = Convert.FromBase64String(item.Value ?? "");
                // Reject obvious placeholder material, not a claim to measure key entropy.
                if (!KeyId(item.Key) || key.Length != 32 || key.Distinct().Count() < 16 || !_keys.TryAdd(item.Key, key))
                    throw InvalidConfiguration();
            }
        }
        catch (FormatException) { throw InvalidConfiguration(); }
        if (_keys.Count is < 1 or > 3 || !_keys.ContainsKey(ActiveKeyId))
            throw InvalidConfiguration();
        if (_keys.Values.Select(key => Convert.ToBase64String(key)).Distinct(StringComparer.Ordinal).Count() != _keys.Count)
            throw InvalidConfiguration();
    }

    public static string GenerateCode() => RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    public static bool IsCode(string? code) => code is { Length: 6 } && code.All(c => c is >= '0' and <= '9');
    public static TimeSpan Ttl(IConfiguration configuration) => TimeSpan.FromMinutes(ReadBounded(configuration, "TtlMinutes", 5, 1, 10));
    public static void RequireDeploymentKeySources(IConfiguration configuration)
    {
        if (configuration is not IConfigurationRoot root)
            throw InvalidConfiguration();
        foreach (var key in configuration.GetSection("Auth:LoginOtp:Keys").GetChildren())
        {
            var source = root.Providers.Reverse().FirstOrDefault(provider => provider.TryGet(key.Path, out _));
            var type = source?.GetType().FullName ?? "";
            if (source == null || new[] { ".Json.", ".Memory.", ".Xml.", ".Ini.", ".CommandLine.", "ChainedConfigurationProvider" }.Any(type.Contains))
                throw new InvalidOperationException("Login OTP keys must come from environment or an external secret-manager provider, never configuration files or test memory settings.");
        }
    }
    private static int ReadBounded(IConfiguration configuration, string name, int fallback, int min, int max)
    {
        var value = configuration[$"Auth:LoginOtp:{name}"];
        if (value == null)
            return fallback;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < min || number > max)
            throw InvalidConfiguration();
        return number;
    }
    public byte[] Create(int userId, string tempToken, string code, long authSecurityVersion = 0) => Compute(ActiveKeyId, Purpose, userId, tempToken, code, authSecurityVersion);
    public bool Verify(string? keyId, string purpose, int userId, string tempToken, string code, byte[]? verifier, long authSecurityVersion = 0)
    {
        if (keyId == null || !_keys.ContainsKey(keyId) || purpose != Purpose || userId <= 0 ||
            string.IsNullOrEmpty(tempToken) || tempToken.Length > 256 || !IsCode(code) || verifier is not { Length: 32 })
            return false;
        if (authSecurityVersion < 0)
            return false;
        var expected = Compute(keyId, purpose, userId, tempToken, code, authSecurityVersion);
        try
        { return CryptographicOperations.FixedTimeEquals(expected, verifier); }
        finally { CryptographicOperations.ZeroMemory(expected); }
    }
    private byte[] Compute(string keyId, string purpose, int userId, string token, string code, long authSecurityVersion)
    {
        if (userId <= 0 || authSecurityVersion < 0 || string.IsNullOrEmpty(token) || token.Length > 256 || !IsCode(code))
            throw new ArgumentException("Invalid login challenge material.");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true), leaveOpen: true);
        // Canonical UTF-8 byte-length-prefixed strings; Int32 user and Int64 version are little-endian.
        writer.Write("TaskRite/LoginOtp/HMAC-SHA256/v1");
        writer.Write(keyId);
        writer.Write(purpose);
        writer.Write(userId);
        writer.Write(authSecurityVersion);
        writer.Write(token);
        writer.Write(code);
        writer.Flush();
        try
        { return HMACSHA256.HashData(_keys[keyId], stream.GetBuffer().AsSpan(0, (int)stream.Length)); }
        finally { CryptographicOperations.ZeroMemory(stream.GetBuffer()); }
    }
    private static bool KeyId(string id) => Regex.IsMatch(id, "\\A[a-z0-9][a-z0-9_-]{0,23}\\z", RegexOptions.CultureInvariant);
    private static InvalidOperationException InvalidConfiguration() => new("Invalid login OTP protection configuration. Supply an independent secret-manager key ring.");
    public override string ToString() => nameof(LoginOtpProtection);
}
