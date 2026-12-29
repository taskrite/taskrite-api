using Microsoft.AspNetCore.Http;
using TaskRite.Api.Extensions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TelemetryPathRedactionTests
{
    private const string Secret = "SYNTHETIC-portal-key-7f3a";

    [Theory]
    [InlineData("/api/customer-ticket-portal/" + Secret, "/api/customer-ticket-portal/{accessKey}")]
    [InlineData("/api/customer-ticket-portal/" + Secret + "/tickets/T-1/messages", "/api/customer-ticket-portal/{accessKey}/tickets/T-1/messages")]
    [InlineData("/API/Customer-Ticket-Portal/" + Secret + "/attachments/x", "/api/customer-ticket-portal/{accessKey}/attachments/x")]
    public void Portal_access_key_never_reaches_the_exported_path(string path, string expected)
    {
        Assert.True(TelemetryPathRedaction.TryRedact(new PathString(path), out var redacted));
        Assert.Equal(expected, redacted);
        Assert.DoesNotContain(Secret, redacted);
    }

    [Theory]
    [InlineData("/api/tasks/12")]
    [InlineData("/api/customer-ticket-portalx/abc")]
    public void Other_paths_are_left_alone(string path)
    {
        Assert.False(TelemetryPathRedaction.TryRedact(new PathString(path), out var redacted));
        Assert.Equal(path, redacted);
    }
}
