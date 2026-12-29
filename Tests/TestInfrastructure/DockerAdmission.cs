using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaskRite.TestIsolation;

// Separate Docker admission path. The existing no-argument native/LocalDB gates stay closed.
// Trust anchor is baked into the digest-attested read-only image, never an env boolean.
public sealed record DockerGrant(string Version, string RunId, string Role, string ContainerId, string Hostname, string Netns,
    int Pid,
    string StartTicks,
    string ArtifactSha256,
    string Catalog,
    string Nonce,
    string SqlHostname,
    string SqlContainerId,
    string NamespaceOwnerId,
    string PidNamespace,
    long ExpiresUnix);

public static class DockerAdmission
{
    public const string Version = "TestIsolationContract/V1:docker-loopback/v1";
    static readonly ConditionalWeakTable<DockerGrant, object> Validated = new();

    public static void EnsureCurrent(DockerGrant g)
    {
        if (!Validated.TryGetValue(g, out _) || g.Pid != Environment.ProcessId || g.ExpiresUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            || !OperatingSystem.IsLinux()
                || g.Netns != new FileInfo("/proc/self/ns/net").LinkTarget
                || g.PidNamespace != new FileInfo("/proc/self/ns/pid").LinkTarget)
            throw new InvalidOperationException("BLOCKED_SAFETY:VALIDATED_PROCESS_GRANT_REQUIRED");
    }

    public static DockerGrant Require(string path, string expectedRun, string expectedRole)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/.dockerenv"))
            throw new InvalidOperationException("BLOCKED_SAFETY:DOCKER_REQUIRED");
        var bytes = File.ReadAllBytes(path);
        var signature = File.ReadAllBytes(path + ".sig");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText("/taskrite-isolation/authority.pem"));
        if (!rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidOperationException("BLOCKED_SAFETY:INVALID_SIGNATURE");
        var g = JsonSerializer.Deserialize<DockerGrant>(bytes) ?? throw new InvalidOperationException("BLOCKED_SAFETY:INVALID_GRANT");
        string value(string key) => File.ReadLines("/proc/self/status").Single(x => x.StartsWith(key + ":")).Split(':', 2)[1].Trim();
        var stat = File.ReadAllText("/proc/self/stat");
        var ticks = stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19];
        var artifact = Assembly.GetEntryAssembly()!.Location;
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(artifact))).ToLowerInvariant();
        var mismatch = new Dictionary<string, bool>
        {
            ["version"] = g.Version != Version,
            ["run"] = g.RunId != expectedRun,
            ["role"] = g.Role != expectedRole,
            ["hostname"] = g.Hostname != File.ReadAllText("/etc/hostname").Trim(),
            ["namespaceOwner"] = g.NamespaceOwnerId?.Length != 64 || g.Hostname != g.NamespaceOwnerId[..12],
            ["pidNamespace"] = g.PidNamespace != new FileInfo("/proc/self/ns/pid").LinkTarget,
            ["netns"] = g.Netns != new FileInfo("/proc/self/ns/net").LinkTarget,
            ["pid"] = g.Pid != Environment.ProcessId,
            ["start"] = g.StartTicks != ticks,
            ["artifact"] = g.ArtifactSha256 != hash,
            ["caps"] = value("CapEff") != "0000000000000000",
            ["nnp"] = value("NoNewPrivs") != "1"
        };
        if (g.Version != Version || g.RunId != expectedRun || !Regex.IsMatch(g.RunId, "^[a-f0-9]{32}$") || g.Role != expectedRole
            || !Regex.IsMatch(g.ContainerId, "^[a-f0-9]{64}$") || g.Hostname != File.ReadAllText("/etc/hostname").Trim()
            || g.NamespaceOwnerId?.Length != 64
                || g.Hostname != g.NamespaceOwnerId[..12]
                || g.PidNamespace != new FileInfo("/proc/self/ns/pid").LinkTarget
            || g.Netns != new FileInfo("/proc/self/ns/net").LinkTarget || g.Pid != Environment.ProcessId || g.StartTicks != ticks
            || g.ArtifactSha256 != hash
                || g.ExpiresUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                || g.ExpiresUnix > DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds()
            || g.Catalog != $"TaskRite_Docker_{g.RunId}_Test" || !Regex.IsMatch(g.Nonce, "^[a-f0-9]{64}$")
            || value("CapEff") != "0000000000000000" || value("NoNewPrivs") != "1"
            || Directory.GetDirectories("/sys/class/net").Any(p => Path.GetFileName(p) != "lo")
            || File.Exists("/var/run/docker.sock") || File.ReadLines("/proc/net/route").Skip(1).Any())
            throw new InvalidOperationException(
                "BLOCKED_SAFETY:GRANT_IDENTITY_MISMATCH:" + string.Join(',', mismatch.Where(x => x.Value).Select(x => x.Key)));
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (Regex.IsMatch(e.Key.ToString()!, "^(https?|all|npm_config)_proxy$", RegexOptions.IgnoreCase)
                && !string.IsNullOrEmpty(e.Value?.ToString()))
                throw new InvalidOperationException("BLOCKED_SAFETY:PROXY_FORBIDDEN");
        Validated.Add(g, new());
        return g;
    }

    public static void Target(DockerGrant g, string source, string catalog)
    {
        EnsureCurrent(g);
        if (source != "127.0.0.1,1433" || catalog != g.Catalog)
            throw new InvalidOperationException("BLOCKED_SAFETY:SQL_TARGET_MISMATCH");
    }
}
