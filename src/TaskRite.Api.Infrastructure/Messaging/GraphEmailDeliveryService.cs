using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Client;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>System-email app-only Graph transport. Success means Accepted, never recipient delivery.</summary>
public sealed class GraphEmailDeliveryService : IEmailDeliveryService
{
    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];
    private const int RequestTimeout = (int)HttpStatusCode.RequestTimeout;
    private const int TooManyRequests = (int)HttpStatusCode.TooManyRequests;

    private readonly Func<CancellationToken, Task<string>> _acquireToken;
    private readonly HttpClient _http;
    private readonly string _sender;
    private readonly string _senderName;
    private readonly ILogger<GraphEmailDeliveryService> _logger;

    public GraphEmailDeliveryService(IConfiguration configuration, HttpClient http, ILogger<GraphEmailDeliveryService> logger)
        : this(GraphEmailSettings.Read(configuration), http, logger, SystemEmailSenderName.Resolve(configuration)) { }

    private GraphEmailDeliveryService(GraphEmailSettings settings, HttpClient http, ILogger<GraphEmailDeliveryService> logger, string senderName)
        : this(settings.Sender, http, logger, CreateTokenProvider(settings), senderName) { }

    internal GraphEmailDeliveryService(string sender, HttpClient http, ILogger<GraphEmailDeliveryService> logger,
        Func<CancellationToken, Task<string>> acquireToken, string? senderName = null)
    {
        _sender = sender.Trim();
        _senderName = SystemEmailSenderName.Clean(senderName) ?? SystemEmailSenderName.Default;
        if (!MailAddress.TryCreate(_sender, out var address) || !address.Address.Equals(_sender, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MSGraph:SenderEmail must be a valid mailbox address.");
        _http = http;
        _logger = logger;
        _acquireToken = acquireToken;
    }

    public Task SendEmailAsync(string recipient, string subject, string body, bool isHtml = false, CancellationToken cancellationToken = default)
        => SendEmailAsync(new SendEmailMessage { To = recipient, Subject = subject, Body = body, IsHtml = isHtml }, cancellationToken);

    public async Task SendEmailAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsDeliverable(message))
            throw new MessageDeliveryException(DeliveryOutcome.PermanentFailure);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(EmailDeliveryBudget.Remaining(message, DateTime.UtcNow));
        var accessToken = await AcquireAccessTokenAsync(deadline.Token, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // A delayed token acquisition must not send a now-expired OTP.
        _ = EmailDeliveryBudget.Remaining(message, DateTime.UtcNow);
        if (deadline.IsCancellationRequested)
            throw new MessageDeliveryException(DeliveryOutcome.TransientFailure);

        using var request = CreateRequest(message, accessToken);
        using var response = await PostOnceAsync(request, message.MessageId, deadline.Token, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw NotAccepted(response, message.MessageId);

        _logger.LogInformation("Graph sendMail request accepted; final delivery is not confirmed. ClientRequestId={ClientRequestId} BodyContentType={BodyContentType} PayloadBytes={PayloadBytes}",
            message.MessageId, BodyContentType(message), request.Content!.Headers.ContentLength);
    }

    private static bool IsDeliverable(SendEmailMessage message)
        => IsValidAddress(message.To)
            && message.Cc.All(IsValidAddress)
            && message.Bcc.All(IsValidAddress)
            && (message.ReplyTo is null || IsValidAddress(message.ReplyTo))
            && !string.IsNullOrWhiteSpace(message.Subject)
            && !string.IsNullOrEmpty(message.Body);

    /// <summary>Token failures happen before sendMail, so the temporary ones are safe to retry, at the QUEUE only.</summary>
    private async Task<string> AcquireAccessTokenAsync(CancellationToken deadline, CancellationToken cancellationToken)
    {
        string accessToken;
        try
        {
            accessToken = await _acquireToken(deadline).WaitAsync(deadline);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (MsalServiceException error)
        {
            _logger.LogWarning("Graph email token acquisition failed. StatusCode={StatusCode}", error.StatusCode);
            var transient = error.StatusCode == TooManyRequests || error.StatusCode >= 500 || error.StatusCode == 0;
            throw new MessageDeliveryException(transient ? DeliveryOutcome.TransientFailure : DeliveryOutcome.PermanentFailure,
                RetryAfter(error.Headers?.RetryAfter, DateTimeOffset.UtcNow));
        }
        catch (MsalClientException)
        {
            throw new MessageDeliveryException(DeliveryOutcome.PermanentFailure);
        }
        catch (Exception error) when (error is MsalException or HttpRequestException or OperationCanceledException)
        {
            throw new MessageDeliveryException(DeliveryOutcome.TransientFailure);
        }

        return string.IsNullOrWhiteSpace(accessToken)
            ? throw new MessageDeliveryException(DeliveryOutcome.PermanentFailure)
            : accessToken;
    }

    private HttpRequestMessage CreateRequest(SendEmailMessage message, string accessToken)
    {
        var graphMessage = new Dictionary<string, object>
        {
            // Same mailbox as the sendMail URL; only the display name is set.
            ["from"] = new { emailAddress = new { name = _senderName, address = _sender } },
            ["subject"] = message.Subject,
            ["body"] = new { contentType = BodyContentType(message), content = message.Body },
            ["toRecipients"] = new[] { GraphRecipient(message.To) }
        };
        if (message.Cc.Count > 0)
            graphMessage["ccRecipients"] = message.Cc.Select(GraphRecipient).ToArray();
        if (message.Bcc.Count > 0)
            graphMessage["bccRecipients"] = message.Bcc.Select(GraphRecipient).ToArray();
        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
            graphMessage["replyTo"] = new[] { GraphRecipient(message.ReplyTo) };
        var payload = new { message = graphMessage, saveToSentItems = true };

        var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(_sender)}/sendMail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        // Correlation only: Graph sendMail does NOT promise idempotency for this ID.
        request.Headers.Add("client-request-id", message.MessageId.ToString());
        request.Headers.Add("return-client-request-id", "true");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        return request;
    }

    // No in-process POST retry: one owner and one POST per queue attempt.
    private async Task<HttpResponseMessage> PostOnceAsync(HttpRequestMessage request, Guid requestId, CancellationToken deadline, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning("Graph email outcome is unknown after transport failure. ClientRequestId={ClientRequestId}", requestId);
            throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        }
    }

    private MessageDeliveryException NotAccepted(HttpResponseMessage response, Guid requestId)
    {
        var status = (int)response.StatusCode;
        var delay = RetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow);
        _logger.LogWarning("Graph sendMail response did not confirm acceptance. StatusCode={StatusCode} ClientRequestId={ClientRequestId}", status, requestId);
        return status switch
        {
            TooManyRequests => new MessageDeliveryException(DeliveryOutcome.TransientFailure, delay),
            RequestTimeout => new MessageDeliveryException(DeliveryOutcome.Unknown),
            >= 400 and < 500 => new MessageDeliveryException(DeliveryOutcome.PermanentFailure),
            _ => new MessageDeliveryException(DeliveryOutcome.Unknown)
        };
    }

    internal static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        var delay = header?.Delta ?? (header?.Date - now);
        return delay is { } value && value > TimeSpan.Zero ? value : null;
    }

    internal static Func<CancellationToken, Task<string>> CreateTokenProvider(GraphEmailSettings settings, IMsalHttpClientFactory? httpClientFactory = null)
    {
        // Reuse one confidential client: its process application cache is preserved across sends.
        var builder = ConfidentialClientApplicationBuilder.Create(settings.ClientId).WithTenantId(settings.Tenant).WithClientSecret(settings.Secret);
        if (httpClientFactory != null)
            builder = builder.WithHttpClientFactory(httpClientFactory);
        var client = builder.Build();
        return async cancellationToken => (await client.AcquireTokenForClient(Scopes).ExecuteAsync(cancellationToken)).AccessToken;
    }

    private static string BodyContentType(SendEmailMessage message) => message.IsHtml ? "HTML" : "Text";
    private static bool IsValidAddress(string? address) => !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address, out _);
    private static object GraphRecipient(string address) => new { emailAddress = new { address } };
}
