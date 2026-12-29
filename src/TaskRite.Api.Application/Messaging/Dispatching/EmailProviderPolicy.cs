using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Messaging.Dispatching;

/// <summary>Single configuration decision shared by DI and application preconditions. No network calls.</summary>
public sealed class EmailProviderPolicy : IEmailProviderPolicy
{
    public static IEmailProviderPolicy Smtp { get; } = new EmailProviderPolicy(new ConfigurationBuilder().Build());
    public SystemEmailProvider Provider { get; }
    public bool RequiresSmtpSettings => Provider == SystemEmailProvider.Smtp;

    public EmailProviderPolicy(IConfiguration configuration)
    {
        var value = configuration["EMAIL_PROVIDER"] ?? configuration["Email:Provider"] ?? "Smtp";
        Provider = Parse(value);
        if (Provider == SystemEmailProvider.MicrosoftGraph)
            _ = GraphEmailSettings.Read(configuration);
    }

    private static SystemEmailProvider Parse(string value)
    {
        if (value.Equals("Smtp", StringComparison.OrdinalIgnoreCase))
            return SystemEmailProvider.Smtp;
        if (value.Equals("MicrosoftGraph", StringComparison.OrdinalIgnoreCase))
            return SystemEmailProvider.MicrosoftGraph;
        throw new InvalidOperationException("EMAIL_PROVIDER must be either 'Smtp' or 'MicrosoftGraph'.");
    }
}
