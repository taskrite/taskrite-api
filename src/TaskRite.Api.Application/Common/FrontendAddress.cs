using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Common;

/// <summary>Address of the web application, used for links and images in outgoing e-mails.</summary>
public static class FrontendAddress
{
    private const string LocalDevelopmentUrl = "http://localhost:3000";

    public static string BaseUrl(IConfiguration configuration)
        => (FirstConfigured(configuration["App:FrontendBaseUrl"], configuration["App:Url"]) ?? LocalDevelopmentUrl).TrimEnd('/');

    public static string LogoUrl(IConfiguration configuration)
        => FirstConfigured(configuration["App:LogoUrl"]) ?? $"{BaseUrl(configuration)}/logo.png";

    private static string? FirstConfigured(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
