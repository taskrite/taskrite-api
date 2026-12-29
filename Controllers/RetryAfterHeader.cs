using System.Text.RegularExpressions;

namespace TaskRite.Api.Controllers;

internal static class RetryAfterHeader
{
    /// <summary>Services report the wait only inside their message; copy it to the Retry-After header when it is there.</summary>
    public static void SetFromMessage(HttpResponse response, string? message)
    {
        var match = Regex.Match(message ?? string.Empty, @"(\d+)\s*(?:saniye|seconds)", RegexOptions.IgnoreCase);
        if (match.Success)
            response.Headers.RetryAfter = match.Groups[1].Value;
    }
}
