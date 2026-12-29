using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Application.Messaging.Dispatching;

/// <summary>Display name of system emails ("TaskRite &lt;noreply@…&gt;"). EMAIL_FROM_NAME or Email:FromName; default TaskRite.</summary>
public static class SystemEmailSenderName
{
    public const string Default = "TaskRite";

    public static string? Configured(IConfiguration configuration)
        => Clean(configuration["EMAIL_FROM_NAME"] ?? configuration["Email:FromName"]);

    public static string Resolve(IConfiguration configuration) => Configured(configuration) ?? Default;

    // A display name is a header value: no line breaks, bounded length.
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var single = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length > 100 ? single[..100] : single;
    }
}
