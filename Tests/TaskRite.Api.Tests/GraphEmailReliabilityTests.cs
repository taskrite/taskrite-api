using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Client;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.ForgotPassword;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace TaskRite.Api.Tests;

/// <summary>No host, real token acquisition, sockets, broker or database is used in these tests.</summary>
public sealed class GraphEmailTransportTests
{
    [Theory]
    [InlineData(3600, 1)]
    [InlineData(0, 2)]
    public async Task Real_msal_application_cache_reuses_valid_tokens_and_reacquires_expired_tokens_offline(int lifetime, int expectedRequests)
    {
        var tokens = 0;
        const string authority = "https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111";
        using var handler = new Handler((request, _) =>
        {
            var uri = request.RequestUri!;
            Assert.Equal("login.microsoftonline.com", uri.Host);
            string json;
            if (uri.AbsolutePath.Contains("/discovery/instance"))
                json = "{\"tenant_discovery_endpoint\":\""
                    + authority
                    + "/v2.0/.well-known/openid-configuration\",\"metadata\":[{\"preferred_network\":\"login.microsoftonline.com\",\"preferred_cache\":\"login.windows.net\",\"aliases\":[\"login.microsoftonline.com\",\"login.windows.net\"]}]}";
            else if (uri.AbsolutePath.Contains("/.well-known/"))
                json = "{\"authorization_endpoint\":\""
                    + authority
                    + "/oauth2/v2.0/authorize\",\"token_endpoint\":\""
                    + authority
                    + "/oauth2/v2.0/token\",\"issuer\":\""
                    + authority
                    + "/v2.0\"}";
            else
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.EndsWith("/oauth2/v2.0/token", uri.AbsolutePath);
                tokens++;
                json = "{\"access_token\":\"offline-token-" + tokens + "\",\"token_type\":\"Bearer\",\"expires_in\":" + lifetime + ",\"ext_expires_in\":" + lifetime + "}";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        });
        using var http = new HttpClient(handler);
        var settings = GraphEmailSettings.Read(EmailProviderAndAuthTests.Config());
        var acquire = GraphEmailDeliveryService.CreateTokenProvider(settings, new MsalFactory(http));
        await acquire(default);
        await acquire(default);
        Assert.Equal(expectedRequests, tokens);
    }

    private sealed class MsalFactory(HttpClient client) : IMsalHttpClientFactory
    {
        public HttpClient GetHttpClient() => client;
    }

    [Fact]
    public async Task Shared_deadline_cancels_inflight_post_as_unknown()
    {
        using var handler = new Handler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http).SendEmailAsync(
            Mail() with { ExpiresAtUtc = DateTime.UtcNow.Add(EmailDeliveryBudget.ExpiryMargin).AddMilliseconds(150) }));
        Assert.Equal(DeliveryOutcome.Unknown, error.Outcome);
        Assert.Equal(1, handler.Calls);
    }

    internal static SendEmailMessage Mail() => new() { To = "recipient@fixture.invalid", Subject = "private-subject", Body = "private-OTP-123456" };

    internal sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> call) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return call(request, token);
        }
    }

    internal static GraphEmailDeliveryService Graph(HttpClient http, Func<CancellationToken, Task<string>>? token = null, ILogger<GraphEmailDeliveryService>? logger = null)
        => new("sender@fixture.invalid", http, logger ?? NullLogger<GraphEmailDeliveryService>.Instance, token ?? (_ => Task.FromResult("synthetic-token")));

    [Theory]
    [InlineData(202, -1)]
    [InlineData(401, 2)]
    [InlineData(403, 2)]
    [InlineData(400, 2)]
    [InlineData(429, 1)]
    [InlineData(500, 3)]
    [InlineData(502, 3)]
    [InlineData(503, 3)]
    [InlineData(408, 3)]
    [InlineData(200, 3)]
    public async Task Http_outcome_is_explicit_and_each_attempt_has_one_post(int status, int outcome)
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using var http = new HttpClient(handler);
        var service = Graph(http);
        if (status == 202)
            await service.SendEmailAsync(Mail());
        else
        {
            var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendEmailAsync(Mail()));
            Assert.Equal((DeliveryOutcome)outcome, error.Outcome);
        }
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(false, 180)]
    [InlineData(true, 7)]
    [InlineData(true, 180)]
    public async Task Throttle_retains_delta_or_http_date_without_nested_retry(bool date, int seconds)
    {
        using var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = date
                ? new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(seconds))
                : new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http).SendEmailAsync(Mail()));
        Assert.Equal(DeliveryOutcome.TransientFailure, error.Outcome);
        Assert.InRange(error.RetryAfter!.Value.TotalSeconds, seconds - 2, seconds + 1);
        Assert.Equal(1, handler.Calls);
        var delay = EmailRetryPolicy.Delay(Mail(), error, 0, 3, DateTime.UtcNow);
        if (seconds == 180)
            Assert.Null(delay);
        else
            Assert.True(delay >= error.RetryAfter);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("nonsense")]
    public async Task Missing_zero_and_invalid_retry_after_use_queue_backoff(string? header)
    {
        using var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429);
            if (header != null)
                response.Headers.TryAddWithoutValidation("Retry-After", header);
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http).SendEmailAsync(Mail()));
        Assert.Equal(TimeSpan.FromSeconds(2), EmailRetryPolicy.Delay(Mail(), error, 0, 3, DateTime.UtcNow));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(429, 1)]
    [InlineData(503, 1)]
    [InlineData(401, 2)]
    [InlineData(403, 2)]
    public async Task Token_endpoint_failure_never_posts_and_preserves_retry_class(int status, int outcome)
    {
        using var handler = new Handler((_, _) => throw new Exception("POST must not happen"));
        using var http = new HttpClient(handler);
        var failure = new MsalServiceException("synthetic-error", "never-log-this-secret", status) { Headers = new HttpResponseMessage().Headers };
        failure.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(9));
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http, _ => Task.FromException<string>(failure)).SendEmailAsync(Mail()));
        Assert.Equal((DeliveryOutcome)outcome, error.Outcome);
        Assert.Equal(0, handler.Calls);
        Assert.Null(error.InnerException);
        if (status == 429)
            Assert.Equal(TimeSpan.FromSeconds(9), error.RetryAfter);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Network_or_send_timeout_has_unknown_outcome(bool timeout)
    {
        using var handler = new Handler((_, _) => timeout
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("private"))
            : Task.FromException<HttpResponseMessage>(new HttpRequestException("private")));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http).SendEmailAsync(Mail()));
        Assert.Equal(DeliveryOutcome.Unknown, error.Outcome);
        Assert.Null(EmailRetryPolicy.Delay(Mail(), error, 0, 3, DateTime.UtcNow));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Shared_deadline_cancels_token_wait_before_any_post()
    {
        using var handler = new Handler((_, _) => throw new Exception("No POST"));
        using var http = new HttpClient(handler);
        CancellationToken observed = default;
        var service = Graph(http, token =>
        {
            observed = token;
            return new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        });
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendEmailAsync(
            Mail() with { ExpiresAtUtc = DateTime.UtcNow.Add(EmailDeliveryBudget.ExpiryMargin).AddMilliseconds(150) }));
        Assert.True(observed.IsCancellationRequested);
        Assert.Equal(DeliveryOutcome.TransientFailure, error.Outcome);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Caller_cancellation_is_propagated_at_token_and_post(bool post)
    {
        using var cts = new CancellationTokenSource();
        using var handler = new Handler((_, token) =>
        {
            cts.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        using var http = new HttpClient(handler);
        var graph = Graph(http, token =>
        {
            if (post)
                return Task.FromResult("fake");
            cts.Cancel();
            return Task.FromCanceled<string>(token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => graph.SendEmailAsync(Mail(), cts.Token));
        Assert.Equal(post ? 1 : 0, handler.Calls);
    }

    [Fact]
    public async Task Expired_message_and_invalid_payload_do_not_acquire_tokens()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("No send")));
        var service = Graph(http, _ => throw new Exception("No token"));
        foreach (var mail in new[]
        {
            Mail() with { ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1) },
            Mail() with { To = "invalid" },
            Mail() with { Subject = "" },
            Mail() with { Bcc = ["invalid"] },
            Mail() with { ReplyTo = "invalid" }
        })
            Assert.Equal(DeliveryOutcome.PermanentFailure, (await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendEmailAsync(mail))).Outcome);
    }

    [Fact]
    public async Task Failure_logs_exclude_credentials_recipients_payload_and_msal_message()
    {
        var logs = new List<string>();
        var logger = new Logger(logs);
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http, logger: logger).SendEmailAsync(Mail()));
        var msal = new MsalServiceException("private-error-code", "private-secret-token", 429);
        await Assert.ThrowsAsync<MessageDeliveryException>(() => Graph(http, _ => Task.FromException<string>(msal), logger).SendEmailAsync(Mail()));
        var text = string.Join(" ", logs);
        foreach (var secret in new[] { "recipient@fixture.invalid", "private-subject", "private-OTP-123456", "synthetic-token", "private-error-code", "private-secret-token" })
            Assert.DoesNotContain(secret, text);
    }

    private sealed class Logger(List<string> logs) : ILogger<GraphEmailDeliveryService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => logs.Add(format(state, error));
    }
}

public sealed class EmailDeliverySafetyTests
{
    [Fact]
    public async Task Append_only_restart_fence_requires_previous_rejection_and_rejects_duplicate_attempts()
    {
        var durable = new HashSet<string>();
        Task<bool> Exists(string key) => Task.FromResult(durable.Contains(key));
        Task<bool> Insert(string key) => Task.FromResult(durable.Add(key));
        Assert.True(await EmailDeliveryExecution.BeginAttemptAsync(0, Exists, Insert));
        Assert.False(await EmailDeliveryExecution.BeginAttemptAsync(0, Exists, Insert));
        Assert.False(await EmailDeliveryExecution.BeginAttemptAsync(1, Exists, Insert));
        await Insert("email.send.v1:rejected:0");
        Assert.True(await EmailDeliveryExecution.BeginAttemptAsync(1, Exists, Insert));
        Assert.False(await EmailDeliveryExecution.BeginAttemptAsync(1, Exists, Insert));
        Assert.False(await EmailDeliveryExecution.BeginAttemptAsync(2, Exists, Insert));
        Assert.Contains("email.send.v1:attempt:0", durable);
        await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.BeginAttemptAsync(4, Exists, Insert));
        await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.BeginAttemptAsync(-1, Exists, Insert));
    }

    [Fact]
    public async Task Rejected_mail_that_returns_before_its_retry_was_queued_takes_the_place_of_that_retry()
    {
        var durable = new HashSet<string> { "email.send.v1:attempt:0", "email.send.v1:rejected:0" };
        Task<bool> Begin(int attempt) => EmailDeliveryExecution.BeginAttemptAsync(attempt, key => Task.FromResult(durable.Contains(key)), key => Task.FromResult(durable.Add(key)));

        Assert.True(await Begin(0));
        // Only one of the returned message and its late retry may send.
        Assert.False(await Begin(1));
        Assert.False(await Begin(0));
    }

    [Fact]
    public void Nonexpiring_mail_delayed_in_queue_can_still_make_its_first_attempt()
    {
        var mail = GraphEmailTransportTests.Mail() with { CreatedAtUtc = DateTime.UtcNow.AddHours(-1) };
        Assert.Equal(EmailDeliveryBudget.AttemptTimeout, EmailDeliveryBudget.Remaining(mail, DateTime.UtcNow));
        Assert.Null(EmailRetryPolicy.Delay(mail, new MessageDeliveryException(DeliveryOutcome.TransientFailure), 0, 3, DateTime.UtcNow));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Tracker_preserves_exact_sanitized_exception_even_if_failure_storage_fails(int outcome)
    {
        var expected = new MessageDeliveryException((DeliveryOutcome)outcome, TimeSpan.FromSeconds(6));
        var actual = await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.TrackAsync(
            () => Task.FromException(expected),
            () => throw new Exception("No acceptance"),
            () => Task.FromException(new IOException("private-sql"))));
        Assert.Same(expected, actual);
        Assert.Null(actual.InnerException);
    }

    [Fact]
    public async Task Accepted_send_followed_by_tracking_failure_is_unknown_never_a_second_post()
    {
        var sends = 0;
        var failures = 0;
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.TrackAsync(() =>
        {
            sends++;
            return Task.CompletedTask;
        }, () => Task.FromException(new IOException("lost-commit")), () =>
        {
            failures++;
            return Task.CompletedTask;
        }));
        Assert.Equal(DeliveryOutcome.Unknown, error.Outcome);
        Assert.Equal(1, sends);
        Assert.Equal(1, failures);
        Assert.Null(EmailRetryPolicy.Delay(GraphEmailTransportTests.Mail(), error, 0, 3, DateTime.UtcNow));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Queue_retries_only_confirmed_transient_with_hard_attempt_and_age_budget(int outcome)
    {
        var mail = GraphEmailTransportTests.Mail();
        var error = new MessageDeliveryException((DeliveryOutcome)outcome, TimeSpan.FromSeconds(11));
        var delay = EmailRetryPolicy.Delay(mail, error, 0, 100, DateTime.UtcNow);
        if (outcome == 1)
            Assert.Equal(TimeSpan.FromSeconds(11), delay);
        else
            Assert.Null(delay);
        Assert.Null(EmailRetryPolicy.Delay(mail, error, 3, 100, DateTime.UtcNow));
        Assert.Null(EmailRetryPolicy.Delay(mail, error, 0, 0, DateTime.UtcNow));
        Assert.Null(EmailRetryPolicy.Delay(mail with { CreatedAtUtc = DateTime.UtcNow.AddMinutes(-3) }, error, 0, 100, DateTime.UtcNow));
        Assert.Null(EmailRetryPolicy.Delay(mail with { ExpiresAtUtc = DateTime.UtcNow.AddSeconds(20) }, error, 0, 3, DateTime.UtcNow));
        Assert.Null(EmailRetryPolicy.Delay(mail, new IOException("unknown"), 0, 3, DateTime.UtcNow));
    }

    [Fact]
    public async Task Durable_marker_blocks_replay_after_crash_acceptance_or_ambiguous_failure()
    {
        // Fake durable state is shared across two execution instances, simulating worker restart.
        var marker = false;
        var sends = 0;
        Task<bool> Begin()
        {
            var claimed = !marker;
            marker = true;
            return Task.FromResult(claimed);
        }
        Task Release()
        {
            marker = false;
            return Task.CompletedTask;
        }
        await EmailDeliveryExecution.FencedAsync(Begin, Release, () =>
        {
            sends++;
            return Task.CompletedTask;
        });
        var replay = await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.FencedAsync(Begin, Release, () =>
        {
            sends++;
            return Task.CompletedTask;
        }));
        Assert.Equal(DeliveryOutcome.Unknown, replay.Outcome);
        Assert.Equal(1, sends);
        // A marker persisted before a process crash also prevents a fresh worker's POST.
        Assert.True(marker);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Fence_releases_only_confirmed_non_acceptance_for_retry(int outcome)
    {
        var marker = false;
        var sends = 0;
        var error = new MessageDeliveryException((DeliveryOutcome)outcome);
        Task<bool> Begin()
        {
            var claimed = !marker;
            marker = true;
            return Task.FromResult(claimed);
        }
        Task Release()
        {
            marker = false;
            return Task.CompletedTask;
        }
        Assert.Same(error, await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.FencedAsync(Begin, Release, () =>
        {
            sends++;
            return Task.FromException(error);
        })));
        Assert.Equal(outcome != 1, marker);
        if (outcome == 1)
            await EmailDeliveryExecution.FencedAsync(Begin, Release, () =>
            {
                sends++;
                return Task.CompletedTask;
            });
        else
            await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.FencedAsync(Begin, Release, () =>
            {
                sends++;
                return Task.CompletedTask;
            }));
        Assert.Equal(outcome == 1 ? 2 : 1, sends);
    }

    [Fact]
    public async Task Cancellation_after_fence_retains_review_marker()
    {
        var released = false;
        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => EmailDeliveryExecution.FencedAsync(() => Task.FromResult(true), () =>
        {
            released = true;
            return Task.CompletedTask;
        }, () => Task.FromCanceled(new CancellationToken(true))));
        Assert.False(released);
        Assert.Equal(DeliveryOutcome.Unknown, error.Outcome);
    }

    [Fact]
    public async Task Direct_acceptance_and_queue_publish_are_distinct_and_expired_otp_is_never_dispatched()
    {
        var mail = GraphEmailTransportTests.Mail();
        var posts = 0;
        var publishes = 0;
        using var http = new HttpClient(new GraphEmailTransportTests.Handler((_, _) =>
        {
            posts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }));
        var direct = new DirectEmailDispatcher(GraphEmailTransportTests.Graph(http), NullLogger<DirectEmailDispatcher>.Instance);
        var publisher = InterfaceStub.Make<IMessagePublisher>((_, _) =>
        {
            publishes++;
            return Task.CompletedTask;
        });
        var queue = new RabbitMqEmailDispatcher(publisher, NullLogger<RabbitMqEmailDispatcher>.Instance);
        await queue.DispatchAsync(mail);
        Assert.Equal(1, publishes);
        Assert.Equal(0, posts);
        await direct.DispatchAsync(mail);
        Assert.Equal(1, posts);
        foreach (var dispatcher in new IEmailDispatcher[] { direct, queue })
            await Assert.ThrowsAsync<MessageDeliveryException>(() => dispatcher.DispatchAsync(mail with { ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1) }));
        Assert.Equal(1, posts);
        Assert.Equal(1, publishes);
    }
}

public sealed class EmailProviderAndAuthTests
{
    [Theory]
    [InlineData(3, "pending", 0)]
    [InlineData(2, "failed", 1)]
    public async Task Registration_commits_but_does_not_describe_unknown_send_as_definite_failure(int outcome, string status, int failedWrites)
    {
        var failures = 0;
        var repository = InterfaceStub.Make<IAuthRepository>((name, _) => name switch
        {
            "UsernameExistsAsync" or "EmailExistsAsync" => Task.FromResult(false),
            "RegisterSelfServeAccountAsync" => Task.FromResult(new RegisterResponse { UserId = 1 }),
            "EnsureEmailVerificationTokenAsync" => Task.FromResult("private-link"),
            _ => throw new Exception("Unexpected SMTP/session call: " + name)
        });
        var tracker = InterfaceStub.Make<IEmailDeliveryTracker>((name, _) => name switch
        {
            "BeginAsync" => Task.FromResult<Guid?>(Guid.NewGuid()),
            "FailedAsync" => Failed(),
            _ => throw new Exception(name)
        });
        Task Failed()
        {
            failures++;
            return Task.CompletedTask;
        }
        var sender = InterfaceStub.Make<IAuthEmailSender>((_, _) => Task.FromException(new MessageDeliveryException((DeliveryOutcome)outcome)));
        var entitlements = InterfaceStub.Make<IEntitlementService>((name, _) => name == "get_Mode" ? DeploymentMode.SaaS : throw new Exception(name));
        var service = new AuthService(repository, sender, Limiter(), InterfaceStub.Deny<IAuthTokenService>(), entitlements, Config(), tracker);
        var result = await service.RegisterAsync(new() { Username = "fixture", Email = "fixture@fixture.invalid", Password = Password, AccountName = "Fixture" });
        Assert.True(result.Succeeded);
        Assert.Equal(status, result.Value!.VerificationDeliveryStatus);
        Assert.Equal(failedWrites, failures);
    }

    [Fact]
    public async Task Real_reset_sender_reaches_graph_without_any_smtp_row()
    {
        var creates = 0;
        var repository = InterfaceStub.Make<IForgotPasswordRepository>((name, _) => name switch
        {
            "GetUserByEmailAsync" => Task.FromResult<ForgotPasswordUser?>(new() { UserId = 1, Name = "Fixture" }),
            "CreateCodeAsync" => Create(),
            _ => throw new Exception("SMTP or unexpected call: " + name)
        });
        Task Create()
        {
            creates++;
            return Task.CompletedTask;
        }
        using var handler = new GraphEmailTransportTests.Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
        using var http = new HttpClient(handler);
        var sender = new ForgotPasswordEmailSender(new DirectEmailDispatcher(GraphEmailTransportTests.Graph(http), NullLogger<DirectEmailDispatcher>.Instance), Config());
        var service = new ForgotPasswordService(repository, sender, Limiter(), emailProvider: new EmailProviderPolicy(Config()));
        Assert.True((await service.SendCodeAsync(new() { Email = "fixture@fixture.invalid" }, "192.0.2.1")).Succeeded);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, creates);
    }

    [Fact]
    public async Task Real_verification_sender_reaches_graph_without_any_smtp_row()
    {
        var state = "pending";
        var repository = InterfaceStub.Make<IAuthRepository>((name, _) => name switch
        {
            "GetUserForVerificationAsync" => Task.FromResult<AuthVerificationUserRecord?>(new()
            {
                UserId = 1,
                Username = "fixture",
                Email = "fixture@fixture.invalid",
                IsActive = true
            }),
            "EnsureEmailVerificationTokenAsync" => Task.FromResult("synthetic-verification-link"),
            _ => throw new Exception("SMTP or unexpected call: " + name)
        });
        var tracker = InterfaceStub.Make<IEmailDeliveryTracker>((name, a) => name switch
        {
            "BeginAsync" => Task.FromResult<Guid?>(Guid.NewGuid()),
            "QueuedAsync" => Task.CompletedTask,
            "DeliverAsync" => Deliver((Func<Task>)a![1]!),
            "StatusAsync" => Task.FromResult(state),
            _ => throw new Exception(name)
        });
        async Task Deliver(Func<Task> send)
        {
            await send();
            state = "sent";
        }
        using var handler = new GraphEmailTransportTests.Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
        using var http = new HttpClient(handler);
        var sender = new AuthEmailSender(new DirectEmailDispatcher(GraphEmailTransportTests.Graph(http), NullLogger<DirectEmailDispatcher>.Instance, tracker), Config());
        var service = new AuthService(repository, sender, Limiter(), InterfaceStub.Deny<IAuthTokenService>(), InterfaceStub.Deny<IEntitlementService>(), Config(), tracker);
        Assert.True((await service.ResendVerificationAsync(new() { Username = "fixture" }, "192.0.2.1")).Succeeded);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("sent", state);
    }

    [Fact]
    public async Task Real_auth_and_reset_senders_preserve_repository_expiry_in_queue_payload()
    {
        var mails = new List<SendEmailMessage>();
        var dispatcher = InterfaceStub.Make<IEmailDispatcher>((_, a) =>
        {
            mails.Add((SendEmailMessage)a![0]!);
            return Task.CompletedTask;
        });
        var expiry = DateTime.UtcNow.AddMinutes(5);
        var config = Config();
        await new AuthEmailSender(dispatcher, config).SendLoginOtpAsync(null, "fixture@fixture.invalid", "Fixture", "123456", expiry);
        await new ForgotPasswordEmailSender(dispatcher, config).SendResetCodeAsync(null, "fixture@fixture.invalid", "Fixture", "123456", expiry);
        Assert.Equal(2, mails.Count);
        Assert.All(mails, m => Assert.Equal(expiry, m.ExpiresAtUtc));
    }

    [Theory]
    [InlineData(300, "5 min")]
    [InlineData(299, "5 min")]
    [InlineData(600, "10 min")]
    [InlineData(20, "1 min")]
    public async Task Reset_email_names_the_real_lifetime_of_the_code(int seconds, string lifetime)
    {
        SendEmailMessage? mail = null;
        var dispatcher = InterfaceStub.Make<IEmailDispatcher>((_, a) =>
        {
            mail = (SendEmailMessage)a![0]!;
            return Task.CompletedTask;
        });
        await new ForgotPasswordEmailSender(dispatcher, Config()).SendResetCodeAsync(null, "fixture@fixture.invalid", "Fixture", "123456", DateTime.UtcNow.AddSeconds(seconds));
        Assert.Contains($">{lifetime}<", mail!.Body);
    }

    private const string Password = "SyntheticOnly123!";
    private static readonly string Hash = PasswordHasher.HashPassword(Password);

    internal static IConfiguration Config(string provider = "MicrosoftGraph") => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["EMAIL_PROVIDER"] = provider,
        ["MSGRAPH_TENANT_ID"] = "11111111-1111-1111-1111-111111111111",
        ["MSGRAPH_CLIENT_ID"] = "22222222-2222-2222-2222-222222222222",
        ["MSGRAPH_CLIENT_SECRET"] = "synthetic-only",
        ["MSGRAPH_SENDER_EMAIL"] = "sender@fixture.invalid",
        ["ConnectionStrings:Default"] = "Server=not-used;Database=not-used;Integrated Security=true"
    }).Build();

    private static IDistributedRateLimiter Limiter()
        => InterfaceStub.Make<IDistributedRateLimiter>((_, a) => Task.FromResult(RateLimitDecision.Allowed((string)a![0]!, "fixture")));

    [Theory]
    [InlineData("MicrosoftGraph", false)]
    [InlineData("Smtp", true)]
    [InlineData("microsoftgraph", false)]
    public void Single_provider_policy_drives_di_and_configuration_validation(string provider, bool smtp)
    {
        var config = Config(provider);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        DependencyInjection.AddTaskRiteInfrastructureLayer(services, config);
        using var container = services.BuildServiceProvider();
        var policy = container.GetRequiredService<IEmailProviderPolicy>();
        Assert.Equal(smtp, policy.RequiresSmtpSettings);
        if (!smtp)
            Assert.IsType<GraphEmailDeliveryService>(container.GetRequiredService<IEmailDeliveryService>());
        else
            Assert.IsType<EmailService>(container.GetRequiredService<IEmailDeliveryService>());
    }

    [Theory]
    [InlineData("MSGRAPH_TENANT_ID")]
    [InlineData("MSGRAPH_CLIENT_ID")]
    [InlineData("MSGRAPH_CLIENT_SECRET")]
    [InlineData("MSGRAPH_SENDER_EMAIL")]
    public void Missing_graph_fields_fail_before_service_or_network(string key)
    {
        var config = Config();
        config[key] = "";
        Assert.Throws<InvalidOperationException>(() => new EmailProviderPolicy(config));
    }

    [Fact]
    public void Invalid_provider_and_mailbox_fail_closed_without_fallback()
    {
        Assert.Throws<InvalidOperationException>(() => new EmailProviderPolicy(Config("unknown")));
        var config = Config();
        config["MSGRAPH_SENDER_EMAIL"] = "invalid";
        Assert.Throws<InvalidOperationException>(() => new EmailProviderPolicy(config));
        Assert.DoesNotContain("synthetic-only", GraphEmailSettings.Read(Config()).ToString());
    }

    [Theory]
    [InlineData("MicrosoftGraph", 0)]
    [InlineData("Smtp", 0)]
    [InlineData("MicrosoftGraph", 401)]
    [InlineData("MicrosoftGraph", 403)]
    [InlineData("MicrosoftGraph", 429)]
    [InlineData("MicrosoftGraph", 503)]
    [InlineData("MicrosoftGraph", -1)]
    public async Task Graph_login_with_no_smtp_row_uses_real_sender_chain_and_failure_never_authenticates(string provider, int failureStatus)
    {
        var smtpReads = 0;
        var mints = 0;
        using var handler = new GraphEmailTransportTests.Handler((_, _) => failureStatus == -1
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("private"))
            : Task.FromResult(new HttpResponseMessage(failureStatus == 0 ? HttpStatusCode.Accepted : (HttpStatusCode)failureStatus)));
        using var http = new HttpClient(handler);
        var config = Config(provider);
        var repository = InterfaceStub.Make<IAuthRepository>((name, _) => name switch
        {
            "GetUserForLoginAsync" => Task.FromResult<AuthUserRecord?>(new()
            {
                UserId = 1,
                Username = "fixture",
                Email = "fixture@fixture.invalid",
                Name = "Fixture",
                PasswordHash = Hash,
                IsActive = true,
                IsEmailVerified = true
            }),
            "GetActiveSmtpSettingsAsync" => ReadSmtp(),
            "CreateLoginOtpAsync" => Mint(),
            _ => throw new Exception("Unexpected session/repository call: " + name)
        });
        Task<AuthSmtpSettings?> ReadSmtp()
        {
            smtpReads++;
            return Task.FromResult<AuthSmtpSettings?>(null);
        }
        Task Mint()
        {
            mints++;
            return Task.CompletedTask;
        }
        var sender = new AuthEmailSender(new DirectEmailDispatcher(GraphEmailTransportTests.Graph(http), NullLogger<DirectEmailDispatcher>.Instance), config);
        var service = new AuthService(
            repository,
            sender,
            Limiter(),
            InterfaceStub.Deny<IAuthTokenService>(),
            InterfaceStub.Deny<IEntitlementService>(),
            config,
            emailProvider: new EmailProviderPolicy(config));
        var result = await service.LoginAsync(new() { Username = "fixture", Password = Password }, "192.0.2.1");
        Assert.Equal(provider == "Smtp" ? 1 : 0, smtpReads);
        Assert.Equal(provider == "Smtp" ? 0 : 1, mints);
        Assert.Equal(provider != "Smtp" && failureStatus == 0, result.Succeeded);
        if (!result.Succeeded)
        {
            Assert.Equal(OperationErrorType.ServiceUnavailable, result.ErrorType);
            Assert.Null(result.Value);
        }
        Assert.Equal(provider == "Smtp" ? 0 : 1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verification_resend_delivery_failure_does_not_disclose_account_existence(bool failure)
    {
        var config = Config();
        var exists = true;
        var sends = 0;
        var repository = InterfaceStub.Make<IAuthRepository>((name, _) => name switch
        {
            "GetUserForVerificationAsync" => Task.FromResult<AuthVerificationUserRecord?>(
                exists ? new() { UserId = 1, Username = "fixture", Email = "fixture@fixture.invalid", IsActive = true } : null),
            "EnsureEmailVerificationTokenAsync" => Task.FromResult("private-link-token"),
            _ => throw new Exception("SMTP read or unexpected repository call: " + name)
        });
        var tracker = InterfaceStub.Make<IEmailDeliveryTracker>((name, _) => name switch
        {
            "BeginAsync" => Task.FromResult<Guid?>(Guid.NewGuid()),
            "QueuedAsync" or "FailedAsync" => Task.CompletedTask,
            "StatusAsync" => Task.FromResult("queued"),
            _ => throw new Exception(name)
        });
        var sender = InterfaceStub.Make<IAuthEmailSender>((_, _) =>
        {
            sends++;
            return failure ? Task.FromException(new MessageDeliveryException(DeliveryOutcome.Unknown)) : Task.CompletedTask;
        });
        var service = new AuthService(repository, sender, Limiter(), InterfaceStub.Deny<IAuthTokenService>(), InterfaceStub.Deny<IEntitlementService>(), config, tracker);
        var known = await service.ResendVerificationAsync(new() { Username = "fixture" }, "192.0.2.1");
        exists = false;
        var unknown = await service.ResendVerificationAsync(new() { Username = "unknown" }, "192.0.2.1");
        Assert.Equal(known.ErrorType, unknown.ErrorType);
        Assert.Equal(known.Value!.Message, unknown.Value!.Message);
        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task Welcome_after_verification_does_not_require_smtp_and_mail_failure_does_not_undo_claim()
    {
        var config = Config();
        var sends = 0;
        var repository = InterfaceStub.Make<IAuthRepository>((name, _) => name == "ClaimEmailVerificationTokenAsync"
            ? Task.FromResult<AuthVerificationUserRecord?>(new() { Email = "fixture@fixture.invalid" })
            : throw new Exception(name));
        var sender = InterfaceStub.Make<IAuthEmailSender>((name, _) =>
        {
            Assert.Equal("SendWelcomeAsync", name);
            sends++;
            return Task.FromException(new MessageDeliveryException(DeliveryOutcome.Unknown));
        });
        var service = new AuthService(repository, sender, Limiter(), InterfaceStub.Deny<IAuthTokenService>(), InterfaceStub.Deny<IEntitlementService>(), config);
        Assert.True((await service.VerifyEmailAsync("fixture-token")).Succeeded);
        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData("MicrosoftGraph", false)]
    [InlineData("MicrosoftGraph", true)]
    [InlineData("Smtp", false)]
    public async Task Reset_keeps_known_unknown_response_identical_for_delivery_failure_and_missing_settings(string provider, bool timeout)
    {
        var exists = true;
        var creates = 0;
        var smtpReads = 0;
        var sends = 0;
        var repository = InterfaceStub.Make<IForgotPasswordRepository>((name, _) => name switch
        {
            "GetUserByEmailAsync" => Task.FromResult<ForgotPasswordUser?>(exists ? new() { UserId = 1, Name = "Fixture" } : null),
            "GetActiveSmtpSettingsAsync" => ReadSmtp(),
            "CreateCodeAsync" => Create(),
            _ => throw new Exception(name)
        });
        Task<ForgotPasswordSmtpSettings?> ReadSmtp()
        {
            smtpReads++;
            return Task.FromResult<ForgotPasswordSmtpSettings?>(null);
        }
        Task Create()
        {
            creates++;
            return Task.CompletedTask;
        }
        var sender = InterfaceStub.Make<IForgotPasswordEmailSender>((_, _) =>
        {
            sends++;
            return Task.FromException(timeout ? new OperationCanceledException("internal-timeout") : new MessageDeliveryException(DeliveryOutcome.PermanentFailure));
        });
        var service = new ForgotPasswordService(repository, sender, Limiter(), emailProvider: new EmailProviderPolicy(Config(provider)));
        var known = await service.SendCodeAsync(new() { Email = "fixture@fixture.invalid" }, "192.0.2.1");
        exists = false;
        var unknown = await service.SendCodeAsync(new() { Email = "unknown@fixture.invalid" }, "192.0.2.1");
        Assert.True(known.Succeeded);
        Assert.Equal(known.Value!.Message, unknown.Value!.Message);
        Assert.Equal(provider == "Smtp" ? 1 : 0, smtpReads);
        Assert.Equal(provider == "Smtp" ? 0 : 1, creates);
        Assert.Equal(provider == "Smtp" ? 0 : 1, sends);
    }

    [Fact]
    public async Task Reset_request_cancellation_is_propagated()
    {
        using var cts = new CancellationTokenSource();
        var repository = InterfaceStub.Make<IForgotPasswordRepository>((name, _) => name switch
        {
            "GetUserByEmailAsync" => Task.FromResult<ForgotPasswordUser?>(new() { UserId = 1 }),
            "CreateCodeAsync" => Task.CompletedTask,
            _ => throw new Exception(name)
        });
        var sender = InterfaceStub.Make<IForgotPasswordEmailSender>((_, _) =>
        {
            cts.Cancel();
            return Task.FromCanceled(cts.Token);
        });
        var service = new ForgotPasswordService(repository, sender, Limiter(), emailProvider: new EmailProviderPolicy(Config()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SendCodeAsync(new() { Email = "fixture@fixture.invalid" }, "192.0.2.1", cts.Token));
    }

    [Fact]
    public async Task Login_otp_expiry_replacement_and_replay_never_create_extra_sessions()
    {
        // Application boundary test with strict atomic in-memory claim; actual SQL predicate acceptance remains separate.
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(5);
        var current = "new";
        var used = false;
        var sessions = 0;
        var repository = InterfaceStub.Make<IAuthRepository>((name, a) => name switch
        {
            "ClaimLoginOtpAsync" => Claim((string)a![0]!, (string)a[1]!),
            "GetOtpUserAsync" => Task.FromResult<AuthOtpUserRecord?>(new() { UserId = 1, Username = "fixture", RoleId = 2 }),
            "CreateRefreshTokenAsync" => Session(),
            _ => throw new Exception(name)
        });
        Task<int?> Claim(string challenge, string code)
        {
            var valid = challenge == current && code == "123456" && !used && expires > now;
            if (valid)
                used = true;
            return Task.FromResult<int?>(valid ? 1 : null);
        }
        Task<Guid> Session()
        {
            sessions++;
            return Task.FromResult(Guid.NewGuid());
        }
        var tokens = InterfaceStub.Make<IAuthTokenService>((name, _) => name == "GenerateRefreshToken"
            ? Convert.ToBase64String(Enumerable.Range(1, 64).Select(i => (byte)i).ToArray())
            : "synthetic-access");
        var service = new AuthService(repository, InterfaceStub.Deny<IAuthEmailSender>(), Limiter(), tokens, InterfaceStub.Deny<IEntitlementService>(), Config());
        Assert.False((await service.VerifyLoginOtpAsync(new() { TempToken = "old", Code = "123456" }, "192.0.2.1")).Succeeded);
        Assert.True((await service.VerifyLoginOtpAsync(new() { TempToken = current, Code = "123456" }, "192.0.2.1")).Succeeded);
        Assert.False((await service.VerifyLoginOtpAsync(new() { TempToken = current, Code = "123456" }, "192.0.2.1")).Succeeded);
        used = false;
        now = expires;
        Assert.False((await service.VerifyLoginOtpAsync(new() { TempToken = current, Code = "123456" }, "192.0.2.1")).Succeeded);
        Assert.Equal(1, sessions);
    }
}
