using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Messaging.Options;
using TaskRite.Api.Extensions;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RequestTrustTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_JWT_handler_keeps_SignalR_query_and_headers_out_of_enabled_diagnostics(bool valid)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = new string('x', 64),
            ["Jwt:Issuer"] = "fixture",
            ["Jwt:Audience"] = "fixture",
            ["Diagnostics:EnableAuthEventLogging"] = "true"
        });
        builder.AddTaskRiteLogging();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        var captured = new Provider();
        builder.Logging.AddProvider(captured);
        builder.Services.AddTaskRiteAuthentication(builder.Configuration);
        builder.Services.AddSingleton<IAuthSessionValidator, newSessionValidator>();
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var token = valid ? new JwtTokenService(builder.Configuration).GenerateAccessToken(7, "fixture", "Member", Guid.NewGuid()) : "synthetic-secret-invalid-token";
        context.Request.Path = "/generalHub/synthetic-secret-path";
        context.Request.QueryString = new("?access_token=" + token);
        context.Request.Headers.Authorization = "Bearer synthetic-secret-header";
        context.Request.Headers.Cookie = "synthetic-secret-cookie";
        var result = await context.AuthenticateAsync();
        Assert.Equal(valid, result.Succeeded);
        Assert.Contains("JWT", captured.Logger.Text);
        Assert.DoesNotContain(token, captured.Logger.Text);
        Assert.DoesNotContain("synthetic-secret", captured.Logger.Text);
    }

    private sealed class newSessionValidator : IAuthSessionValidator
    {
        public Task<bool> IsActiveAsync(ClaimsPrincipal? p, CancellationToken c = default) => Task.FromResult(true);
        public Task RevokeAsync(ClaimsPrincipal p, CancellationToken c = default) => Task.CompletedTask;
    }

    private sealed class Provider : ILoggerProvider
    {
        public Capture<object> Logger = new();
        public ILogger CreateLogger(string category) => Logger;
        public void Dispose() { }
    }

    [Theory]
    [InlineData("10.10.10.10", false)]
    [InlineData("127.0.0.1", true)]
    public async Task Forwarded_headers_only_change_identity_from_known_peer(string peer, bool trusted)
    {
        var services = new ServiceCollection();
        services.AddTaskRiteForwardedHeaders(new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        var middleware = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, LoggerFactory.Create(_ => { }), sp.GetRequiredService<IOptions<ForwardedHeadersOptions>>());
        await middleware.Invoke(context);
        Assert.Equal(trusted ? "203.0.113.9" : peer, context.Connection.RemoteIpAddress!.ToString());
        Assert.Equal(trusted ? "https" : "", context.Request.Scheme);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Forwarded_address_sent_by_the_visitor_is_neither_used_nor_able_to_hide_the_real_one(int forwardLimit)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ReverseProxy:ForwardLimit"] = forwardLimit.ToString() }).Build();
        var services = new ServiceCollection();
        services.AddTaskRiteForwardedHeaders(configuration);
        using var sp = services.BuildServiceProvider();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        // The proxy appends the address it saw to the visitor's header, but writes the scheme only once.
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.99, 203.0.113.9";
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        await new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, sp.GetRequiredService<IOptions<ForwardedHeadersOptions>>()).Invoke(context);
        Assert.Equal(("203.0.113.9", "https"), (context.Connection.RemoteIpAddress!.ToString(), context.Request.Scheme));
    }

    [Fact]
    public async Task Successful_request_does_not_reflect_client_secret_in_scope_or_response()
    {
        const string secret = "synthetic-secret-Access-Refresh-Password-OTP";
        var logger = new Capture<CorrelationIdMiddleware>();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/" + secret;
        context.Request.QueryString = new("?access_token=" + secret);
        context.Request.Headers.Authorization = "Bearer " + secret;
        context.Request.Headers.Cookie = secret;
        context.Request.Headers["X-Correlation-ID"] = secret;
        await new CorrelationIdMiddleware(_ => Task.CompletedTask, logger).InvokeAsync(context);
        Assert.DoesNotContain(secret, logger.Text);
        Assert.DoesNotContain(secret, context.TraceIdentifier);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(context.Response.Headers.ToDictionary(x => x.Key, x => x.Value.ToString())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ephemeral_email_consumer_never_accesses_DB_and_redacts_SMTP_failure(bool fail)
    {
        var sender = new Sender { Fail = fail };
        var services = new ServiceCollection().AddSingleton<IEmailDeliveryService>(sender).BuildServiceProvider();
        var options = Options.Create(new MessagingOptions { RabbitMQ = new() { MaxRetryCount = 0 } });
        var logger = new Capture<EmailMessageConsumer>();
        // Null stores are tripwires: any attempted DB/tracker access makes this test fail.
        using var connection = new RabbitMqConnection(options, NullLogger<RabbitMqConnection>.Instance);
        var publisher = DispatchProxy.Create<IModel, ChannelProxy>();
        var transport = DispatchProxy.Create<IConnection, ConnectionProxy>();
        ((ConnectionProxy)(object)transport).Publisher = publisher;
        typeof(RabbitMqConnection).GetField("_connection", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(connection, transport);
        using var consumer = new EmailMessageConsumer(connection, new MessagingQueueNames(options), options, services.GetRequiredService<IServiceScopeFactory>(), null!, logger);
        var channel = DispatchProxy.Create<IModel, ChannelProxy>();
        var baseType = typeof(RabbitMqConsumerBackgroundService<SendEmailMessage>);
        var message = new SendEmailMessage { To = "fixture@example.test", Subject = "Synthetic", Body = "synthetic-secret", SuppressPersistence = true };
        var args = new BasicDeliverEventArgs
        {
            Body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message)),
            BasicProperties = DispatchProxy.Create<IBasicProperties, PropertiesProxy>(),
            DeliveryTag = 1
        };
        await (Task)baseType.GetMethod("OnReceivedAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(
            consumer,
            new object[] { channel, args, CancellationToken.None })!;
        Assert.Equal(1, sender.Calls);
        Assert.DoesNotContain("synthetic-secret", logger.Text);
        Assert.DoesNotContain("inner-secret", logger.Text);
        var proxy = (ChannelProxy)(object)channel;
        Assert.Equal(1, proxy.Acks);
        Assert.Equal(fail ? 1 : 0, ((ChannelProxy)(object)publisher).Publishes);
        if (fail)
            Assert.Contains("FailureType", logger.Text);
    }

    public class PropertiesProxy : DispatchProxy
    {
        private readonly Dictionary<string, object?> values = new();

        protected override object? Invoke(MethodInfo? target, object?[]? args)
        {
            if (target!.Name.StartsWith("set_"))
            {
                values[target.Name[4..]] = args![0];
                return null;
            }
            if (values.TryGetValue(target.Name[4..], out var value))
                return value;
            return target.ReturnType.IsValueType ? Activator.CreateInstance(target.ReturnType) : null;
        }
    }

    public class ConnectionProxy : DispatchProxy
    {
        public IModel Publisher = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_IsOpen" => true,
            "CreateModel" => Publisher,
            "Close" or "Dispose" => null,
            _ => throw new InvalidOperationException("Unexpected offline transport operation")
        };
    }

    public class ChannelProxy : DispatchProxy
    {
        public int Acks, Publishes;

        protected override object? Invoke(MethodInfo? target, object?[]? args)
        {
            if (target?.Name == "get_IsOpen")
                return true;
            if (target?.Name == "WaitForConfirms")
                return true;
            if (target?.Name == "BasicAck")
                Acks++;
            if (target?.Name == "BasicPublish")
                Publishes++;
            return target?.Name == "CreateBasicProperties" ? DispatchProxy.Create<IBasicProperties, PropertiesProxy>() : null;
        }
    }

    private sealed class Sender : IEmailDeliveryService
    {
        public bool Fail;
        public int Calls;

        public Task SendEmailAsync(string r, string s, string b, bool h = false, CancellationToken c = default)
        {
            Calls++;
            if (Fail)
                throw new InvalidOperationException("synthetic-secret", new Exception("inner-secret"));
            return Task.CompletedTask;
        }
    }

    private sealed class Capture<T> : ILogger<T>
    {
        public string Text = "";

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Text += JsonSerializer.Serialize(state);
            return null;
        }

        public bool IsEnabled(LogLevel l) => true;
        public void Log<TState>(LogLevel l, EventId e, TState s, Exception? ex, Func<TState, Exception?, string> f) => Text += f(s, ex) + ex;
    }
}
