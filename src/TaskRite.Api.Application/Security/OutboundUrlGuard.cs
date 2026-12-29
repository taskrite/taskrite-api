using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace TaskRite.Api.Application.Security;

public interface IOutboundDnsResolver
{
    Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken = default);
}

public sealed class SystemOutboundDnsResolver : IOutboundDnsResolver
{
    public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken = default)
    {
        return Dns.GetHostAddressesAsync(host, cancellationToken);
    }
}

public sealed class OutboundEgressPolicyException : HttpRequestException
{
    public OutboundEgressPolicyException()
        : base("Outbound egress policy rejected the connection target.")
    {
    }
}

public sealed record OutboundUrlValidationResult(
    bool IsAllowed,
    string Outcome,
    string Reason,
    Uri? Uri,
    IReadOnlyList<IPAddress> ResolvedAddresses)
{
    public static OutboundUrlValidationResult Allowed(Uri uri, IReadOnlyList<IPAddress> addresses)
        => new(true, "success", "Allowed", uri, addresses);

    public static OutboundUrlValidationResult Denied(string outcome, string reason, Uri? uri = null, IReadOnlyList<IPAddress>? addresses = null)
        => new(false, outcome, reason, uri, addresses ?? Array.Empty<IPAddress>());
}

public static class OutboundUrlGuard
{
    private static readonly Regex DecimalIntegerHost = new(@"^\d+$", RegexOptions.Compiled);
    private static readonly IPAddress CloudMetadataIPv6 = IPAddress.Parse("fd00:ec2::254");

    public static async Task<OutboundUrlValidationResult> ValidateAsync(
        string? url,
        OutboundEgressOptions options,
        IOutboundDnsResolver resolver,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            return OutboundUrlValidationResult.Denied("blocked", "URL is required.");
        if (url.Length > options.NormalizedMaxUrlLength)
            return OutboundUrlValidationResult.Denied("blocked", "URL exceeds configured length limit.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return OutboundUrlValidationResult.Denied("blocked", "URL is not absolute.");
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return OutboundUrlValidationResult.Denied("blocked_scheme", "Only HTTP and HTTPS URLs are allowed.", uri);
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return OutboundUrlValidationResult.Denied("blocked_userinfo", "URL userinfo credentials are not allowed.", uri);
        if (string.IsNullOrWhiteSpace(uri.Host))
            return OutboundUrlValidationResult.Denied("blocked", "URL host is required.", uri);

        var host = NormalizeHost(uri);
        if (IsLocalhost(host))
            return OutboundUrlValidationResult.Denied("blocked_localhost", "Localhost destinations are not allowed.", uri);
        if (IPAddress.TryParse(host, out var literal))
        {
            if (!options.AllowIpLiterals || !IsAddressAllowed(literal, options))
                return OutboundUrlValidationResult.Denied("blocked_ip_literal", "IP literal destinations are not allowed.", uri);
            return OutboundUrlValidationResult.Allowed(uri, new[] { literal });
        }
        if (DecimalIntegerHost.IsMatch(host))
            return OutboundUrlValidationResult.Denied("blocked_ip_literal", "Numeric host representations are not allowed.", uri);
        if (IsAllowListMode(options) && !IsHostAllowedByAllowList(host, options.AllowList))
        {
            return OutboundUrlValidationResult.Denied("allowlist_denied", "Host is not in the egress allowlist.", uri);
        }

        IPAddress[] addresses;
        try
        {
            addresses = await resolver.GetHostAddressesAsync(host, cancellationToken);
        }
        catch
        {
            return OutboundUrlValidationResult.Denied("dns_failed", "DNS resolution failed.", uri);
        }

        if (addresses.Length == 0)
            return OutboundUrlValidationResult.Denied("dns_failed", "DNS returned no addresses.", uri);

        foreach (var address in addresses)
        {
            if (!IsAddressAllowed(address, options))
            {
                return OutboundUrlValidationResult.Denied("blocked_address", "DNS resolved to a non-permitted address.", uri, addresses);
            }
        }

        return OutboundUrlValidationResult.Allowed(uri, addresses);
    }

    public static bool IsAddressAllowed(IPAddress address, OutboundEgressOptions options)
    {
        var classification = Classify(address);
        return classification == AddressClassification.Public
            || classification == AddressClassification.PrivateNetwork && IsPrivateNetworkMode(options);
    }

    private static string NormalizeHost(Uri uri) => NormalizeHost(uri.IdnHost.Length > 0 ? uri.IdnHost : uri.Host);

    private static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    private static bool IsLocalhost(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("localhost.localdomain", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowListMode(OutboundEgressOptions options)
        => string.Equals(options.Mode, OutboundEgressModes.AllowList, StringComparison.OrdinalIgnoreCase);

    private static bool IsPrivateNetworkMode(OutboundEgressOptions options)
        => string.Equals(options.Mode, OutboundEgressModes.AllowPrivateNetworks, StringComparison.OrdinalIgnoreCase);

    private static bool IsHostAllowedByAllowList(string host, IEnumerable<string>? allowList)
    {
        if (allowList == null)
            return false;
        foreach (var rawPattern in allowList)
        {
            var pattern = NormalizeHost(rawPattern ?? string.Empty);
            if (string.IsNullOrWhiteSpace(pattern))
                continue;
            if (pattern.StartsWith("*."))
            {
                var suffix = pattern[1..];
                if (host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && host.Length > suffix.Length)
                    return true;
                continue;
            }

            if (host.Equals(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static AddressClassification Classify(IPAddress rawAddress)
    {
        var ip = rawAddress.IsIPv4MappedToIPv6 ? rawAddress.MapToIPv4() : rawAddress;
        if (IPAddress.IsLoopback(ip))
            return AddressClassification.Loopback;

        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => ClassifyIPv4(ip.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => ClassifyIPv6(ip),
            _ => AddressClassification.Reserved
        };
    }

    private static AddressClassification ClassifyIPv4(byte[] address) => address switch
    {
        [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] => AddressClassification.PrivateNetwork,
        [169, 254, ..] => AddressClassification.LinkLocal,
        [0, ..] => AddressClassification.Reserved,
        [100, >= 64 and <= 127, ..] => AddressClassification.Reserved, // Carrier-grade NAT
        [192, 0, 0, _] => AddressClassification.Reserved, // IETF protocol assignments
        [198, 18 or 19, ..] => AddressClassification.Reserved, // Benchmarking
        [192, 0, 2, _] or [198, 51, 100, _] or [203, 0, 113, _] => AddressClassification.Reserved, // Documentation
        [>= 224, ..] => AddressClassification.Reserved, // Multicast, future use and broadcast
        _ => AddressClassification.Public
    };

    private static AddressClassification ClassifyIPv6(IPAddress ip)
    {
        if (ip.IsIPv6LinkLocal)
            return AddressClassification.LinkLocal;
        // The metadata service of AWS lies inside the unique-local range, so it has to be refused before that range.
        if (ip.Equals(CloudMetadataIPv6))
            return AddressClassification.Reserved;

        var bytes = ip.GetAddressBytes();
        if (ip.IsIPv6UniqueLocal || (bytes[0] & 0xFE) == 0xFC)
            return AddressClassification.PrivateNetwork;

        var isSpecial = ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || ip.IsIPv6Teredo || ip.Equals(IPAddress.IPv6Any);
        return isSpecial || !IsGloballyRoutableIPv6(bytes) ? AddressClassification.Reserved : AddressClassification.Public;
    }

    // Do not treat IPv4-compatible/NAT64/6to4 transition or unallocated IPv6
    // space as globally routable endpoints that could translate to private IPv4.
    private static bool IsGloballyRoutableIPv6(byte[] address)
    {
        var isGlobalUnicast = (address[0] & 0xE0) == 0x20; // 2000::/3
        var isNonRoutable = address switch
        {
            [0x20, 0x02, ..] => true, // 6to4
            [0x20, 0x01, 0x0D, 0xB8, ..] => true, // Documentation
            [0x20, 0x01, 0x00, 0x02, ..] => true, // Benchmarking
            [0x20, 0x01, 0x00, >= 0x10 and <= 0x2F, ..] => true, // ORCHID and ORCHIDv2
            _ => false
        };
        return isGlobalUnicast && !isNonRoutable;
    }

    private enum AddressClassification
    {
        Public,
        PrivateNetwork,
        Loopback,
        LinkLocal,
        Reserved
    }
}
