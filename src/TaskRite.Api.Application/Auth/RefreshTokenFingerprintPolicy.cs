using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Auth;

// Fingerprints are secret-derived lookup material, never bearer tokens or log fields.
public sealed class RefreshTokenFingerprintPolicy
{
    private const string Prefix = "rtf:v1:";
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    public bool UseHmac { get; }
    public string? ActiveKeyId { get; }
    public bool LegacyReadEnabled { get; }
    public DateTimeOffset? LegacyReadUntilUtc { get; }
    public bool LegacyReadsAllowed => LegacyReadEnabled && _clock.GetUtcNow() >= _legacyStarted && _clock.GetUtcNow() < LegacyReadUntilUtc;
    private readonly DateTimeOffset _legacyStarted;

    public RefreshTokenFingerprintPolicy(IConfiguration config, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        var section = config.GetSection("Auth:RefreshTokens");
        var mode = section["Mode"] ?? "Preparation";
        if (mode is not ("Preparation" or "HmacV1"))
            Fail();
        UseHmac = mode == "HmacV1";
        if (!bool.TryParse(section["LegacyReadEnabled"] ?? "false", out var legacy))
            Fail();
        LegacyReadEnabled = legacy;
        if (legacy)
        {
            _legacyStarted = ParseUtc(section["LegacyReadStartedUtc"]);
            LegacyReadUntilUtc = ParseUtc(section["LegacyReadUntilUtc"]);
            if (LegacyReadUntilUtc <= _legacyStarted || LegacyReadUntilUtc - _legacyStarted > TimeSpan.FromDays(7))
                Fail();
        }
        if (!UseHmac)
            return; // Schema-independent preparation retains existing SHA256 writes.
        ActiveKeyId = section["ActiveKeyId"];
        if (!ValidKeyId(ActiveKeyId))
            Fail();
        try
        {
            foreach (var item in section.GetSection("Keys").GetChildren())
            {
                if (!ValidKeyId(item.Key))
                    Fail();
                var key = Convert.FromBase64String(item.Value ?? "");
                if (key.Length != 32 || !_keys.TryAdd(item.Key, key))
                    Fail();
            }
        }
        catch (FormatException) { Fail(); }
        if (_keys.Count is < 1 or > 3 || !_keys.ContainsKey(ActiveKeyId!))
            Fail();
    }

    public string ForWrite(string raw)
    {
        if (!IsCanonicalBearer(raw))
            throw new InvalidOperationException("Invalid refresh token material.");
        return UseHmac ? Fingerprint(raw, ActiveKeyId!) : LegacySha256(raw);
    }
    public IReadOnlyList<string> ForLookup(string? raw)
    {
        // Reject DB fingerprints/digests as bearer input, including during dual-read.
        if (!IsCanonicalBearer(raw))
            return Array.Empty<string>();
        var result = new List<string>();
        if (UseHmac)
        {
            result.Add(Fingerprint(raw!, ActiveKeyId!));
            foreach (var id in _keys.Keys.Where(id => id != ActiveKeyId).Order(StringComparer.Ordinal))
                result.Add(Fingerprint(raw!, id));
        }
        if (!UseHmac || LegacyReadsAllowed)
            result.Add(LegacySha256(raw!));
        if (LegacyReadsAllowed)
            result.Add(raw!);
        return result.AsReadOnly();
    }
    public void RequireWriteLocator(string value)
    {
        if (UseHmac ? !IsKnownFingerprint(value, out var keyId) || keyId != ActiveKeyId : !IsLegacyDigest(value))
            throw new InvalidOperationException("Invalid refresh token storage representation.");
    }
    public void RequireLookupLocator(string value)
    {
        if (UseHmac && IsKnownFingerprint(value, out _))
            return;
        if ((!UseHmac || LegacyReadsAllowed) && IsLegacyDigest(value))
            return;
        if (LegacyReadsAllowed && IsCanonicalBearer(value))
            return;
        throw new InvalidOperationException("Invalid refresh token lookup representation.");
    }
    public bool IsLegacyLocator(string value) => !IsKnownFingerprint(value, out _);
    public bool Matches(string raw, string stored)
    {
        if (!IsCanonicalBearer(raw) || !IsKnownFingerprint(stored, out var id))
            return false;
        var expected = Fingerprint(raw, id!);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(stored));
    }
    public static bool IsCanonicalBearer(string? value)
    {
        if (value is null || value.Length != 88)
            return false;
        Span<byte> bytes = stackalloc byte[64];
        return Convert.TryFromBase64String(value, bytes, out var count) && count == 64 && Convert.ToBase64String(bytes) == value;
    }
    private string Fingerprint(string raw, string id)
    {
        var data = Encoding.UTF8.GetBytes("TaskRite/UserRefreshToken/Fingerprint/v1\0" + id + "\0" + raw);
        try
        { return Prefix + id + ":" + Convert.ToHexString(HMACSHA256.HashData(_keys[id], data)).ToLowerInvariant(); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    private bool IsKnownFingerprint(string? value, out string? id)
    {
        id = null;
        if (value is null || !value.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        var parts = value[Prefix.Length..].Split(':');
        if (parts.Length != 2 || !_keys.ContainsKey(parts[0]) || !IsLegacyDigest(parts[1]))
            return false;
        id = parts[0];
        return true;
    }
    private static bool IsLegacyDigest(string? value) => value is not null && Regex.IsMatch(value, "\\A[0-9a-f]{64}\\z");
    private static string LegacySha256(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    private static bool ValidKeyId(string? id) => id is not null && Regex.IsMatch(id, "\\A[a-z0-9][a-z0-9_-]{0,23}\\z");
    private static DateTimeOffset ParseUtc(string? value)
    {
        if (value is null || !value.EndsWith('Z') || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || result.Offset != TimeSpan.Zero)
            Fail();
        return DateTimeOffset.Parse(value!, CultureInfo.InvariantCulture);
    }
    private static void Fail() => throw new InvalidOperationException("Invalid refresh token protection configuration.");
    public override string ToString() => nameof(RefreshTokenFingerprintPolicy);
}
