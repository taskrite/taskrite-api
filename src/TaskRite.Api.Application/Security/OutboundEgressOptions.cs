namespace TaskRite.Api.Application.Security;

public sealed class OutboundEgressOptions
{
    public const int DefaultConnectTimeoutSeconds = 10;
    public const int DefaultMaxUrlLength = 4096;

    public string Mode { get; set; } = OutboundEgressModes.PublicInternetOnly;
    public string[] AllowList { get; set; } = Array.Empty<string>();
    // Deployment-owned opt-in for private on-prem GitLab IP endpoints.
    public bool AllowIpLiterals { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = DefaultConnectTimeoutSeconds;
    public int MaxUrlLength { get; set; } = DefaultMaxUrlLength;

    public int NormalizedConnectTimeoutSeconds => Math.Clamp(ConnectTimeoutSeconds, 1, 30);
    public int NormalizedMaxUrlLength => Math.Clamp(MaxUrlLength, 128, 8192);
}

public static class OutboundEgressModes
{
    public const string PublicInternetOnly = nameof(PublicInternetOnly);
    public const string AllowList = nameof(AllowList);
    public const string AllowPrivateNetworks = nameof(AllowPrivateNetworks);
}
