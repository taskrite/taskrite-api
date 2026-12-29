using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GraphEmailDeliveryServiceTests
{
    [Fact]
    public async Task HtmlTurkishMessageUsesUtf8GraphJsonAndPowerShellEquivalentFields()
    {
        HttpRequestMessage? captured = null;
        string? requestJson = null;
        byte[]? rawBytes = null;
        using var http = new HttpClient(new CapturingHandler(async request =>
        {
            captured = request;
            requestJson = await request.Content!.ReadAsStringAsync();
            rawBytes = await request.Content.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Headers = { { "request-id", "graph-request-test" } }
            };
        }));
        var sender = new GraphEmailDeliveryService(
            "noreply@example.com", http, NullLogger<GraphEmailDeliveryService>.Instance,
            _ => Task.FromResult("isolated-test-token"));
        const string subject = "TaskRite | Giriş Doğrulama Kodu";
        const string html = "<html><body>Giriş doğrulama kodu: 123456 — ş, ı, ğ, ü</body></html>";

        await sender.SendEmailAsync(new SendEmailMessage
        {
            To = "qa-recipient@example.test",
            Subject = subject,
            Body = html,
            IsHtml = true
        });

        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured!.Method);
        Assert.Equal("application/json", captured.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", captured.Content.Headers.ContentType.CharSet!.Trim('"').ToLowerInvariant());
        Assert.Equal("Bearer", captured.Headers.Authorization!.Scheme);
        Assert.Equal("isolated-test-token", captured.Headers.Authorization.Parameter);
        Assert.Equal("true", captured.Headers.GetValues("return-client-request-id").Single());
        Assert.Equal("https://graph.microsoft.com/v1.0/users/noreply%40example.com/sendMail", captured.RequestUri!.AbsoluteUri);

        Assert.NotNull(rawBytes);
        Assert.Equal(Encoding.UTF8.GetBytes(requestJson!), rawBytes!);
        using var json = JsonDocument.Parse(requestJson!);
        var root = json.RootElement;
        var message = root.GetProperty("message");
        Assert.Equal(subject, message.GetProperty("subject").GetString());
        Assert.Equal("HTML", message.GetProperty("body").GetProperty("contentType").GetString());
        Assert.Equal(html, message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("qa-recipient@example.test", message.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.False(message.TryGetProperty("ccRecipients", out _));
        Assert.False(message.TryGetProperty("bccRecipients", out _));
        Assert.False(message.TryGetProperty("replyTo", out _));
        Assert.True(root.GetProperty("saveToSentItems").GetBoolean());
        var from = message.GetProperty("from").GetProperty("emailAddress");
        Assert.Equal("TaskRite", from.GetProperty("name").GetString());
        Assert.Equal("noreply@example.com", from.GetProperty("address").GetString());
    }

    [Fact]
    public async Task ConfiguredSenderNameIsUsedAndHeaderBreaksAreRemoved()
    {
        string? requestJson = null;
        using var http = new HttpClient(new CapturingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }));
        var sender = new GraphEmailDeliveryService("noreply@example.com", http, NullLogger<GraphEmailDeliveryService>.Instance,
            _ => Task.FromResult("isolated-test-token"), "TaskRite\r\nBcc: x@example.test");
        await sender.SendEmailAsync(new SendEmailMessage { To = "qa-recipient@example.test", Subject = "s", Body = "b" });
        using var json = JsonDocument.Parse(requestJson!);
        Assert.Equal("TaskRite  Bcc: x@example.test", json.RootElement.GetProperty("message").GetProperty("from").GetProperty("emailAddress").GetProperty("name").GetString());
    }

    [Fact]
    public void SystemSenderNameDefaultsToTaskRiteAndPrefersEnvironment()
    {
        static IConfiguration Config(Dictionary<string, string?> values)
            => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        Assert.Equal("TaskRite", SystemEmailSenderName.Resolve(Config(new())));
        Assert.Null(SystemEmailSenderName.Configured(Config(new() { ["Email:FromName"] = "  " })));
        Assert.Equal("Ops", SystemEmailSenderName.Resolve(Config(new() { ["Email:FromName"] = "TaskRite", ["EMAIL_FROM_NAME"] = "Ops" })));
    }

    [Fact]
    public async Task OptionalRecipientsAndReplyToAreSerializedOnlyWhenProvided()
    {
        string? requestJson = null;
        using var http = new HttpClient(new CapturingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }));
        var sender = new GraphEmailDeliveryService(
            "noreply@example.com", http, NullLogger<GraphEmailDeliveryService>.Instance,
            _ => Task.FromResult("isolated-test-token"));

        await sender.SendEmailAsync(new SendEmailMessage
        {
            To = "qa@example.test",
            Cc = ["cc@example.test"],
            Bcc = ["bcc@example.test"],
            ReplyTo = "reply@example.test",
            Subject = "HTML smoke",
            Body = "<p>hello</p>",
            IsHtml = true
        });

        using var json = JsonDocument.Parse(requestJson!);
        var message = json.RootElement.GetProperty("message");
        Assert.Equal("cc@example.test", message.GetProperty("ccRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("bcc@example.test", message.GetProperty("bccRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("reply@example.test", message.GetProperty("replyTo")[0].GetProperty("emailAddress").GetProperty("address").GetString());
    }

    [Fact]
    public async Task AcceptedRequestDiagnosticsDoNotLogRecipientSubjectBodyOtpOrToken()
    {
        var logs = new List<string>();
        using var http = new HttpClient(new CapturingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted))));
        var sender = new GraphEmailDeliveryService(
            "noreply@example.com", http, new CapturingLogger<GraphEmailDeliveryService>(logs),
            _ => Task.FromResult("fake-access-token-never-log"));

        await sender.SendEmailAsync(new SendEmailMessage
        {
            To = "private-recipient@example.test",
            Subject = "private-subject",
            Body = "private-body-OTP-987654",
            IsHtml = true
        });

        var diagnostic = string.Join("\n", logs);
        Assert.Contains("Graph sendMail request accepted", diagnostic);
        Assert.DoesNotContain("private-recipient@example.test", diagnostic);
        Assert.DoesNotContain("private-subject", diagnostic);
        Assert.DoesNotContain("private-body-OTP-987654", diagnostic);
        Assert.DoesNotContain("987654", diagnostic);
        Assert.DoesNotContain("fake-access-token-never-log", diagnostic);
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request);
    }

    private sealed class CapturingLogger<T>(ICollection<string> logs) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => logs.Add(formatter(state, exception));
    }
}
