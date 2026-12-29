using System.Net.Mail;
using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Messaging.Dispatching;

public sealed record GraphEmailSettings(string Tenant, string ClientId, string Secret, string Sender)
{
    // Do not render this record: generated record ToString would otherwise contain the secret.
    public override string ToString() => "Graph email settings [redacted]";

    public static GraphEmailSettings Read(IConfiguration configuration)
    {
        string Required(string key, string alias)
        {
            var value = configuration[key] ?? configuration[alias];
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException($"{key} is required for MicrosoftGraph email.");
            return value.Trim();
        }

        var settings = new GraphEmailSettings(
            Required("MSGRAPH_TENANT_ID", "MSGraph:TenantId"),
            Required("MSGRAPH_CLIENT_ID", "MSGraph:ClientId"),
            Required("MSGRAPH_CLIENT_SECRET", "MSGraph:ClientSecret"),
            Required("MSGRAPH_SENDER_EMAIL", "MSGraph:SenderEmail"));
        if (!MailAddress.TryCreate(settings.Sender, out var address) || !address.Address.Equals(settings.Sender, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MSGraph:SenderEmail must be a valid mailbox address.");
        return settings;
    }
}
