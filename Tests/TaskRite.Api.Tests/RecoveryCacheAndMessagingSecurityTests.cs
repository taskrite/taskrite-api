using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Messaging.Options;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

// Offline only: actual services, synthetic adapters, no SQL/SMTP/broker/network.
public class RecoveryCacheAndMessagingSecurityTests
{
    [Fact]
    public async Task Recovery_ConcurrentAdmissionLimitsSideEffects()
    {
        var store = new Counter();
        var repo = new RecoveryRepository(true) { Hold = true };
        var mail = new Mail();
        var service = new ForgotPasswordService(repo, mail, Limiter(store));
        var requests = Enumerable.Range(0, 8).Select(_ => service.SendCodeAsync(new() { Email = "synthetic@example.invalid" }, "192.0.2.1")).ToArray();
        repo.Release.TrySetResult();
        var results = await Task.WhenAll(requests);
        Assert.Equal(5, mail.Sent);
        Assert.Equal(5, repo.Codes);
        Assert.Equal(5, results.Count(r => r.Succeeded));
        Assert.Equal(3, results.Count(r => r.ErrorType == OperationErrorType.TooManyRequests));
        Assert.Equal(new[] { 5, 8, 8 }, store.Counts.Order().ToArray());
    }

    [Fact]
    public async Task Recovery_UnknownAndKnownHaveIdenticalHttpResponseAndBudget()
    {
        var a = new Counter();
        var b = new Counter();
        var ma = new Mail();
        var mb = new Mail();
        async Task<IActionResult> Send(bool exists, Counter store, Mail mail)
        {
            var controller = new ForgotPasswordController(new ForgotPasswordService(new RecoveryRepository(exists), mail, Limiter(store)))
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            return await controller.SendCode(new() { Email = "synthetic@example.invalid" }, default);
        }
        var known = Assert.IsType<OkObjectResult>(await Send(true, a, ma));
        var unknown = Assert.IsType<OkObjectResult>(await Send(false, b, mb));
        Assert.Equal(JsonSerializer.Serialize(known.Value), JsonSerializer.Serialize(unknown.Value));
        Assert.Equal(new[] { 1, 1, 1 }, a.Counts.Order().ToArray());
        Assert.Equal(new[] { 1, 1, 1 }, b.Counts.Order().ToArray());
        Assert.Equal(1, ma.Sent);
        Assert.Equal(0, mb.Sent);
    }

    [Fact]
    public async Task Recovery_MailFailureDoesNotRevealExistence()
    {
        var failed = await new ForgotPasswordService(new RecoveryRepository(true), new Mail { Fail = true }, Limiter(new())).SendCodeAsync(
            new() { Email = "synthetic@example.invalid" },
            "192.0.2.1");
        var absent = await new ForgotPasswordService(new RecoveryRepository(false), new Mail(), Limiter(new())).SendCodeAsync(
            new() { Email = "synthetic@example.invalid" },
            "192.0.2.1");
        Assert.True(failed.Succeeded);
        Assert.Equal(JsonSerializer.Serialize(absent.Value), JsonSerializer.Serialize(failed.Value));
    }

    [Fact]
    public async Task Columns_WarmCacheRequiresCurrentMembershipAndPreservesAllowedReads()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        bool allowed = true;
        int reads = 0;
        var repository = Stub<IProductColumnRepository>((name, args) => name switch
        {
            "HasProductAccessAsync" => Task.FromResult(allowed && (int)args[0]! == 9),
            "ListForUserAsync" => Task.FromResult(
                (HasAccess: allowed
                    && (int)args[0]! == 9, Columns: (IReadOnlyCollection<ProductColumnDto>)(++reads > 0
                        ? new[] { new ProductColumnDto { ProductId = 9 } }
                        : Array.Empty<ProductColumnDto>()))),
            _ => throw new Exception("Unexpected call: " + name)
        });
        var service = new ProductColumnService(new User(), repository, null!, cache);
        Assert.True((await service.ListAsync(9)).Succeeded);
        Assert.True((await service.ListAsync(9)).Succeeded);
        Assert.Equal(1, reads);
        allowed = false;
        Assert.Equal(OperationErrorType.Forbidden, (await service.ListAsync(9)).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await service.ListAsync(10)).ErrorType);
    }

    [Fact]
    public async Task GitLab_WarmMetadataIsFilteredAfterPermissionRevoke()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        bool member = true, canRead = true;
        int dataReads = 0;
        var access = Stub<IGitLabIntegrationAccessRepository>((name, args) => Task.FromResult(member));
        var configs = Stub<IGitLabConnectionStore>((name, args) =>
        {
            dataReads++;
            return Task.FromResult(new List<ProductGitIntegrationDto> { new() { Id = 5, ProductId = 9 }, new() { Id = 6, ProductId = 9 } });
        });
        var permissions = Stub<IGitLabPermissionService>((name, args) => Task.FromResult(OperationResult<IReadOnlyCollection<int>>.Success(
            canRead ? new[] { 5 } : Array.Empty<int>())));
        var service = new GitLabIntegrationManagementService(new User(), access, configs, permissions, null!, cache, null!);
        Assert.Single((await service.GetConfigAsync(9)).Value!);
        canRead = false;
        Assert.Empty((await service.GetConfigAsync(9)).Value!);
        Assert.Equal(1, dataReads);
        member = false;
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetConfigAsync(9)).ErrorType);
    }

    [Theory]
    [InlineData("ack")]
    [InlineData("nack")]
    [InlineData("timeout")]
    [InlineData("return")]
    [InlineData("closed")]
    public void Rabbit_RepublishRequiresConfirmAndNoMandatoryReturn(string mode)
    {
        var channel = DispatchProxy.Create<IModel, Channel>();
        var spy = (Channel)(object)channel;
        spy.Mode = mode;
        var method = typeof(RabbitMqConsumerBackgroundService<object>).GetMethod("Republish", BindingFlags.NonPublic | BindingFlags.Static)!;
        var properties = Props();
        properties.MessageId = "synthetic";
        object?[] args = new object?[] { channel, "synthetic.dlq", properties, new byte[] { 1 }, 2, TimeSpan.FromSeconds(1), "Unknown" };
        var error = Record.Exception(() => method.Invoke(null, args));
        if (mode == "ack")
            Assert.Null(error);
        else
            Assert.NotNull(error);
        Assert.Contains("ConfirmSelect", spy.Trace);
        Assert.True(spy.Trace.IndexOf("ConfirmSelect") < spy.Trace.IndexOf("BasicPublish"));
        if (mode != "closed")
            Assert.Contains("WaitForConfirms", spy.Trace);
        Assert.Equal("synthetic", spy.Properties?.MessageId);
        Assert.Equal(2, spy.Properties?.Headers["x-retry-count"]);
        Assert.Equal("Unknown", spy.Properties?.Headers["x-delivery-outcome"]);
    }

    [Theory]
    [InlineData("ack")]
    [InlineData("nack")]
    [InlineData("timeout")]
    [InlineData("return")]
    [InlineData("closed")]
    [InlineData("dispose")]
    public async Task Rabbit_HandoffFailureNeverAcknowledgesOriginal(string mode)
    {
        var options = Options.Create(new MessagingOptions());
        var publisher = DispatchProxy.Create<IModel, Channel>();
        ((Channel)(object)publisher).Mode = mode;
        var transport = Stub<IConnection>((name, args) => name switch
{
    "get_IsOpen" => true,
    "CreateModel" => publisher,
    _ => throw new Exception("Unexpected transport call")
});
        var connection = new RabbitMqConnection(options, NullLogger<RabbitMqConnection>.Instance);
        typeof(RabbitMqConnection).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(connection, transport);
        using var worker = new Worker(connection, options);
        var consumer = DispatchProxy.Create<IModel, Channel>();
        var spy = (Channel)(object)consumer;
        var type = typeof(RabbitMqConsumerBackgroundService<object>);
        await (Task)type.GetMethod("HandleFailureAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(
            worker,
            new object?[]
            {
                consumer,
                new BasicDeliverEventArgs { DeliveryTag = 1, BasicProperties = Props(), Body = new byte[] { 1 } },
                null,
                Guid.Empty,
                0,
                new IOException("Synthetic failure"),
                CancellationToken.None
            })!;
        if (mode == "ack")
        {
            Assert.Contains("BasicAck", spy.Trace);
            Assert.DoesNotContain("BasicNack", spy.Trace);
        }
        else
        {
            Assert.DoesNotContain("BasicAck", spy.Trace);
            Assert.Contains("BasicNack", spy.Trace);
        }
    }

    private sealed class Worker(RabbitMqConnection connection, IOptions<MessagingOptions> options)
        : RabbitMqConsumerBackgroundService<object>(connection, options, null!, null!, NullLogger.Instance)
    {
        protected override string QueueName => "synthetic";
        protected override string MessageType => "synthetic";
        protected override Guid GetMessageId(object message) => Guid.Empty;
        protected override Task HandleMessageAsync(object message, IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
    }

    private static IBasicProperties Props() => DispatchProxy.Create<IBasicProperties, Properties>();

    public class Properties : DispatchProxy
    {
        private readonly Dictionary<string, object?> values = new();

        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            var name = m!.Name;
            if (name.StartsWith("set_"))
            {
                values[name[4..]] = a![0];
                return null;
            }
            if (name.StartsWith("get_"))
            {
                if (values.TryGetValue(name[4..], out var value))
                    return value;
                return m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null;
            }
            throw new NotSupportedException(name);
        }
    }

    private static DistributedRateLimiter Limiter(Counter store) => new(store, new Clock(), new Monitor(), NullLogger<DistributedRateLimiter>.Instance);

    private static T Stub<T>(Func<string, object?[], object?> fn) where T : class
    {
        var p = DispatchProxy.Create<T, Proxy>();
        ((Proxy)(object)p).Handler = fn;
        return p;
    }

    public class Proxy : DispatchProxy
    {
        public Func<string, object?[], object?> Handler = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? a) => Handler(m!.Name, a ?? []);
    }

    public class Channel : DispatchProxy
    {
        public string Mode = "ack";
        public List<string> Trace = new();
        public IBasicProperties? Properties;
        private EventHandler<BasicReturnEventArgs>? returned;

        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            Trace.Add(m!.Name);
            switch (m.Name)
            {
                case "get_IsOpen":
                    return true;
                case "Dispose":
                    if (Mode == "dispose")
                        throw new IOException("Synthetic publisher disposal failure");
                    break;
                case "CreateBasicProperties":
                    return Props();
                case "add_BasicReturn":
                    returned += (EventHandler<BasicReturnEventArgs>)a![0]!;
                    break;
                case "remove_BasicReturn":
                    returned -= (EventHandler<BasicReturnEventArgs>)a![0]!;
                    break;
                case "BasicPublish":
                    Properties = (IBasicProperties)a![3]!;
                    if (Mode == "return")
                        returned?.Invoke(this, new() { ReplyCode = 312 });
                    if (Mode == "closed")
                        throw new IOException("Synthetic closed channel");
                    break;
                case "WaitForConfirms":
                    if (Mode == "timeout")
                        throw new TimeoutException("Synthetic timeout");
                    return Mode != "nack";
            }
            return null;
        }
    }

    private sealed class User : ICurrentUserService
    {
        public int UserId => 7;
        public bool IsAuthenticated => true;
    }

    private sealed class Clock : IRateLimitClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    private sealed class Monitor : IOptionsMonitor<DistributedRateLimitOptions>
    {
        public DistributedRateLimitOptions CurrentValue { get; } = new();
        public DistributedRateLimitOptions Get(string? n) => CurrentValue;
        public IDisposable? OnChange(Action<DistributedRateLimitOptions, string?> f) => null;
    }

    private sealed class Counter : IRateLimitCounterStore
    {
        private readonly object gate = new();
        private readonly Dictionary<string, RateLimitCounterSnapshot> counters = new(StringComparer.Ordinal);

        public int[] Counts
        {
            get
            {
                lock (gate)
                    return counters.Values.Select(x => x.Count).ToArray();
            }
        }

        public Task<RateLimitCounterSnapshot?> GetAsync(string k, DateTimeOffset now, CancellationToken ct = default)
        {
            lock (gate)
                return Task.FromResult(counters.TryGetValue(k, out var x) && x.ExpiresAt > now ? x : null);
        }

        public Task<RateLimitCounterSnapshot> IncrementAsync(string k, DateTimeOffset now, TimeSpan w, CancellationToken ct = default)
        {
            lock (gate)
            {
                var x = counters.TryGetValue(k, out var old) && old.ExpiresAt > now ? new RateLimitCounterSnapshot(old.Count + 1, old.ExpiresAt) : new(1, now + w);
                counters[k] = x;
                return Task.FromResult(x);
            }
        }

        public Task ClearAsync(string k, CancellationToken ct = default)
        {
            lock (gate)
                counters.Remove(k);
            return Task.CompletedTask;
        }
    }

    private sealed class Mail : IForgotPasswordEmailSender
    {
        public int Sent;
        public bool Fail;

        public Task SendResetCodeAsync(ForgotPasswordSmtpSettings? s, string e, string n, string code, DateTime expiry, CancellationToken ct = default)
        {
            if (Fail)
                throw new IOException("Synthetic mail outage");
            Interlocked.Increment(ref Sent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecoveryRepository(bool exists) : IForgotPasswordRepository
    {
        public bool Hold;
        public int Codes;
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ForgotPasswordUser?> GetUserByEmailAsync(string e, CancellationToken ct = default)
        {
            if (Hold)
                await Release.Task;
            return exists ? new() { UserId = 1, Name = "Synthetic" } : null;
        }

        public Task CreateCodeAsync(int id, string e, string c, DateTime expiry, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Codes);
            return Task.CompletedTask;
        }

        public Task<ForgotPasswordSmtpSettings?> GetActiveSmtpSettingsAsync(CancellationToken ct = default) => Task.FromResult<ForgotPasswordSmtpSettings?>(new());
        public Task<int?> VerifyCodeAsync(string e, string c, string t, DateTime expiry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> CompletePasswordResetAsync(string e, string t, string hash, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
