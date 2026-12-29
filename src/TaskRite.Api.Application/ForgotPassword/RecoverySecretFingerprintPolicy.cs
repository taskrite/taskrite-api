using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.ForgotPassword;

public sealed class RecoverySecretFingerprintPolicy
{
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    public string ActiveKeyId { get; }
    private readonly DateTimeOffset? _legacyUntil;
    public RecoverySecretFingerprintPolicy(IConfiguration config)
    {
        var section = config.GetSection("Auth:RecoverySecrets");
        ActiveKeyId = section["ActiveKeyId"] ?? "";
        try
        {
            foreach (var item in section.GetSection("Keys").GetChildren())
            {
                if (item.Value is null)
                    continue;
                var key = Convert.FromBase64String(item.Value ?? "");
                if (!KeyId(item.Key) || key.Length != 32 || key.Distinct().Count() < 16 || !_keys.TryAdd(item.Key, key))
                    throw InvalidConfiguration();
            }
        }
        catch (FormatException) { throw InvalidConfiguration(); }
        if (!KeyId(ActiveKeyId) || _keys.Count is < 1 or > 3 || !_keys.ContainsKey(ActiveKeyId) || _keys.Values.Select(Convert.ToBase64String).Distinct().Count() != _keys.Count)
            throw InvalidConfiguration();
        // Legacy reading is a separately enabled, absolute, short-lived drain window. New writes never use plaintext.
        if (section.GetValue<bool>("AllowLegacyPlaintext"))
        {
            if (!DateTimeOffset.TryParseExact(section["LegacyReadUntilUtc"], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)
                || until.Offset != TimeSpan.Zero || until > DateTimeOffset.UtcNow.AddHours(24))
                throw InvalidConfiguration();
            _legacyUntil = until;
        }
    }
    public bool AllowLegacyNow => _legacyUntil > DateTimeOffset.UtcNow;
    public string ForWrite(string purpose, int userId, string email, string secret) => Compute(ActiveKeyId, purpose, userId, email, secret);
    public string[] ForLookup(string purpose, int userId, string email, string secret) => _keys.Keys.Select(id => Compute(id, purpose, userId, email, secret)).ToArray();
    private string Compute(string id, string purpose, int userId, string email, string secret)
    {
        if (purpose is not ("recovery-code" or "password-reset") || userId <= 0 || string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(secret) || secret.Length > 256)
            throw new ArgumentException("Invalid recovery challenge material.");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write("TaskRite/Recovery/HMAC-SHA256/v1");
        writer.Write(id);
        writer.Write(purpose);
        writer.Write(userId);
        writer.Write(email.Trim().ToLowerInvariant());
        writer.Write(secret);
        writer.Flush();
        try
        { return "rcf:v1:" + id + ":" + Convert.ToHexString(HMACSHA256.HashData(_keys[id], stream.GetBuffer().AsSpan(0, (int)stream.Length))).ToLowerInvariant(); }
        finally { CryptographicOperations.ZeroMemory(stream.GetBuffer()); }
    }
    public static void RequireDeploymentKeySources(IConfiguration config)
    {
        if (config is not IConfigurationRoot root)
            throw InvalidConfiguration();
        foreach (var key in config.GetSection("Auth:RecoverySecrets:Keys").GetChildren())
        {
            var provider = root.Providers.Reverse().FirstOrDefault(p => p.TryGet(key.Path, out _));
            var type = provider?.GetType().FullName ?? "";
            if (provider == null || new[] { ".Json.", ".Memory.", ".Xml.", ".Ini.", ".CommandLine.", "ChainedConfigurationProvider" }.Any(type.Contains))
                throw new InvalidOperationException("Recovery keys must come from environment or an external secret-manager provider.");
        }
    }
    private static bool KeyId(string id) => Regex.IsMatch(id, "\\A[a-z0-9][a-z0-9_-]{0,23}\\z", RegexOptions.CultureInvariant);
    private static InvalidOperationException InvalidConfiguration() => new("Invalid recovery secret protection configuration. Supply an independent secret-manager key ring.");
    public override string ToString() => nameof(RecoverySecretFingerprintPolicy);
}
