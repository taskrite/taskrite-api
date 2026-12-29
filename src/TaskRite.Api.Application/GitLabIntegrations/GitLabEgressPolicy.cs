using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Application.GitLabIntegrations;

public interface IGitLabEgressPolicy
{
    OutboundEgressOptions NetworkOptions { get; }
    Task<OutboundUrlValidationResult> ValidateAsync(string? url, bool baseUrl = false, CancellationToken cancellationToken = default);
}

public sealed class GitLabEgressPolicy(IConfiguration configuration, IOutboundDnsResolver resolver) : IGitLabEgressPolicy
{
    public static bool SameOrigin(string left, string right) => Uri.TryCreate(left, UriKind.Absolute, out var a)
        && Uri.TryCreate(right, UriKind.Absolute, out var b)
        && string.Equals(a.GetLeftPart(UriPartial.Authority), b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    private bool IsSaaS => DeploymentSettings.IsSaaS(configuration);
    private bool AllowPrivate => !IsSaaS && configuration.GetValue<bool>("GitLab:Egress:AllowPrivateNetworks");
    public OutboundEgressOptions NetworkOptions => new()
    {
        Mode = AllowPrivate ? OutboundEgressModes.AllowPrivateNetworks : OutboundEgressModes.PublicInternetOnly,
        AllowIpLiterals = AllowPrivate,
        ConnectTimeoutSeconds = configuration.GetValue("GitLab:Egress:ConnectTimeoutSeconds", 10)
    };

    public async Task<OutboundUrlValidationResult> ValidateAsync(string? url, bool baseUrl = false, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return OutboundUrlValidationResult.Denied("blocked", "GitLab URL is invalid.");
        var allowHttp = !IsSaaS && configuration.GetValue<bool>("GitLab:Egress:AllowHttp");
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowHttp && uri.Scheme == Uri.UriSchemeHttp))
            return OutboundUrlValidationResult.Denied("blocked_scheme", "GitLab requires HTTPS.");
        var ports = configuration.GetSection("GitLab:Egress:AllowedPorts").Get<int[]>() ?? new[] { 443 };
        if (!ports.Contains(uri.Port))
            return OutboundUrlValidationResult.Denied("blocked_port", "GitLab port is not permitted.");
        if (!string.IsNullOrEmpty(uri.Fragment) || (baseUrl && !string.IsNullOrEmpty(uri.Query)))
            return OutboundUrlValidationResult.Denied("blocked", "GitLab base URL cannot contain a query or fragment.");
        return await OutboundUrlGuard.ValidateAsync(url, NetworkOptions, resolver, cancellationToken);
    }
}
