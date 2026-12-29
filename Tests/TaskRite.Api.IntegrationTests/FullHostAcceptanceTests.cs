using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.HealthChecks;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Common.HealthChecks;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class FullHostAcceptanceTests
{
    [Fact]
    public async Task DirectFullHostRunsEnabledWorkersAndRestartAndSqlFailureStayClosed()
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        await using (var host = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await host.WaitWorkersAsync();
            Assert.Equal(
                new[]
                {
                    "CalendarReminderBackgroundService", "CallCleanup", "CallQuotaWorker", "CdnUploadRecovery",
                    "CdnObjectDeletionWorker", "DeliveryFollowupReconciler", "InstallationAccountAdoption",
                    "RealtimeSingleInstanceLease", "SqlConnectionWarmupService", "SqlPerformanceObserver",
                    "SprintAnalyticsWorker", "SprintEventOutboxWorker", "SprintCompletionBackgroundService",
                    "SupportOperationsWorker", "TaskDueDateReminderBackgroundService"
                }.Order(),
                host.ApplicationWorkers);
            var response = await host.Http.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(database.Connection, body);
            Assert.DoesNotContain("Synthetic", body); // No business rows are exposed by readiness.
        }
        // A fresh host must execute its own cycles; no old in-memory success survives restart.
        await using (var restarted = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await restarted.WaitWorkersAsync();
        }
        // Non-readable Dashboard SQL fails the warmup observation even if Default is usable.
        await using (var broken = await RuntimeHost.StartAsync(
            database,
            "Direct",
            new() { ["ConnectionStrings:Dashboard"] = database.Connection.Replace(database.Catalog, database.Catalog + "_Missing") }))
        {
            await RuntimeHost.Until(() => broken.Registry.Status("SqlConnectionWarmupService") == "failed");
        }
    }

    [Fact]
    public async Task RabbitMqConsumersDeliverDeduplicateRejectFailuresAndRestartWithOwnedBroker()
    {
        var port = Environment.GetEnvironmentVariable("TASKRITE_TEST_RABBITMQ_PORT");
        Assert.True(int.TryParse(port, out _), "Run the owned RabbitMQ test-service runner; broker acceptance cannot be skipped.");
        await using var database = await AcceptanceDatabase.CreateAsync();
        var settings = new Dictionary<string, string?>
        {
            ["Messaging:RabbitMQ:HostName"] = "127.0.0.1",
            ["Messaging:RabbitMQ:Port"] = port,
            ["Messaging:RabbitMQ:UserName"] = "taskrite-tests",
            ["Messaging:RabbitMQ:Password"] = "isolated-test-only",
            ["Messaging:InstancePrefix"] = "test-" + Guid.NewGuid().ToString("N"),
            ["Messaging:RabbitMQ:MaxRetryCount"] = "0"
        };
        await using (var host = await RuntimeHost.StartAsync(database, "RabbitMQ", settings))
        {
            await host.WaitWorkersAsync();
            await RuntimeHost.Until(() => host.Consumers.All(c => c.IsConsumerActive));
            var message = new CreateNotificationMessage
            {
                MessageId = Guid.NewGuid(),
                UserIds = new[] { 101 },
                ProductId = 1,
                Title = "Synthetic",
                Content = "Synthetic"
            };
            using var scope = host.App.Services.CreateScope();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
            await notifications.DispatchAsync(message);
            await RuntimeHost.Until(() => host.Delivery.Notifications.Count == 1);
            await RuntimeHost.Until(async () =>
            {
                await using var sql = new SqlConnection(database.Connection);
                return await sql.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM Messaging.ProcessedMessages WHERE MessageId=@Id",
                    new { Id = message.MessageId }) == 1;
            });
            await notifications.DispatchAsync(message);
            // A later distinct message is a consumption barrier for the duplicate.
            await notifications.DispatchAsync(new CreateNotificationMessage
            {
                MessageId = Guid.NewGuid(),
                UserIds = new[] { 101 },
                ProductId = 1,
                Title = "Barrier",
                Content = "Synthetic"
            });
            await RuntimeHost.Until(() => host.Delivery.Notifications.Count == 2);
            Assert.Single(host.Delivery.Notifications.Where(id => id == message.MessageId));
            var email = scope.ServiceProvider.GetRequiredService<IEmailDispatcher>();
            await email.DispatchAsync(new SendEmailMessage
            {
                MessageId = Guid.NewGuid(),
                To = "recipient@example.invalid",
                Subject = "Synthetic",
                Body = "Synthetic",
                SuppressPersistence = true
            });
            await RuntimeHost.Until(() => host.Delivery.Emails == 1);
            host.Delivery.Fail = true;
            await notifications.DispatchAsync(new CreateNotificationMessage
            {
                MessageId = Guid.NewGuid(),
                UserIds = new[] { 101 },
                ProductId = 1,
                Title = "Failure",
                Content = "Synthetic"
            });
            await RuntimeHost.Until(() => host.Delivery.Failures == 1);
            host.Delivery.Fail = false;
            var broker = host.App.Services.GetRequiredService<RabbitMqConnection>();
            using var channel = broker.GetConnection().CreateModel();
            var queues = host.App.Services.GetRequiredService<MessagingQueueNames>();
            await RuntimeHost.Until(() => channel.QueueDeclarePassive(queues.NotificationCreate + ".dlq").MessageCount == 1);
            var stopped = host.App.Services.GetServices<IHostedService>().OfType<EmailMessageConsumer>().Single();
            await stopped.StopAsync(default);
            Assert.False(stopped.IsConsumerActive);
            broker.Dispose(); // Actual transport close; the other consumer must also cease being ready.
            Assert.All(host.Consumers, c => Assert.False(c.IsConsumerActive));
        }
        await using (var restarted = await RuntimeHost.StartAsync(database, "RabbitMQ", settings))
        {
            await restarted.WaitWorkersAsync();
            await RuntimeHost.Until(() => restarted.Consumers.All(c => c.IsConsumerActive));
        }
    }
}

internal sealed class RuntimeHost : IAsyncDisposable
{
    public WebApplication App { get; }
    public HttpClient Http { get; }
    public DeliverySink Delivery { get; }
    public WorkerReadinessRegistry Registry => App.Services.GetRequiredService<WorkerReadinessRegistry>();
    public IConsumerReadiness[] Consumers => App.Services.GetServices<IHostedService>().OfType<IConsumerReadiness>().ToArray();

    public List<string> ApplicationWorkers
        => App.Services
            .GetServices<IHostedService>()
            .Where(s => s.GetType().Assembly == typeof(OptionalFeatureReadinessCheck).Assembly
                || s.GetType().Assembly == typeof(SchemaMigrationHealthCheck).Assembly)
            .Select(s => s.GetType().Name)
            .Order()
            .ToList();

    private readonly string storage;

    private RuntimeHost(WebApplication app, string root, DeliverySink delivery)
    {
        App = app;
        storage = root;
        Delivery = delivery;
        Http = new() { BaseAddress = new Uri(app.Urls.Single()) };
    }

    public static async Task<RuntimeHost> StartAsync(
        AcceptanceDatabase database,
        string provider,
        Dictionary<string, string?>? extra = null,
        Action<IServiceCollection>? configure = null,
        Action<string>? initializeStorage = null,
        string environmentName = "Development")
    {
        var storage = Path.Combine(Path.GetTempPath(), "TaskRite_TestHost_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(storage, "uploads"));
        initializeStorage?.Invoke(storage);
        var settings = database.Settings();
        settings["Messaging:Provider"] = provider;
        settings["Jwt:SecretKey"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        settings["Jwt:Issuer"] = "taskrite-tests";
        settings["Jwt:Audience"] = "taskrite-tests";
        settings["FileStorage:RootPath"] = storage;
        settings["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        foreach (var pair in extra ?? new())
            settings[pair.Key] = pair.Value;
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName, ContentRootPath = storage });
        b.Configuration.Sources.Clear();
        b.Configuration.AddInMemoryCollection(settings);
        b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Logging.ClearProviders();
        b.Logging.AddProvider(new FixtureReadinessDiagnostics());
        b.Services.AddTaskRiteAuthentication(b.Configuration);
        b.Services.AddTaskRiteCorsPolicy(b.Configuration, b.Environment);
        b.Services.AddTaskRiteCoreServices(b.Configuration, b.WebHost);
        b.Services.AddTaskRiteApplicationServices(b.Configuration);
        b.Services.AddTaskRiteLicensing(b.Configuration);
        b.Services.AddTaskRiteCalls(b.Configuration);
        var delivery = new DeliverySink();
        b.Services.Replace(ServiceDescriptor.Singleton<IEmailDeliveryService>(delivery));
        b.Services.Replace(ServiceDescriptor.Singleton<INotificationDeliveryService>(delivery));
        configure?.Invoke(b.Services);
        b.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
        var app = b.Build();
        app.UseTaskRiteApiPipeline();
        try
        {
            await app.StartAsync();
            return new RuntimeHost(app, storage, delivery);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async Task WaitWorkersAsync()
    {
        try
        {
            foreach (var worker in new[]
            {
                "SqlConnectionWarmupService", "CdnUploadRecovery", "CdnObjectDeletionWorker",
                "CalendarReminderBackgroundService", "TaskDueDateReminderBackgroundService", "CallCleanup", "CallQuotaEnforce"
            })
                await Until(() => Registry.Status(worker) == "succeeded");
        }
        catch
        {
            FixtureReadinessDiagnostics.Snapshot(this, "wait-workers-failed");
            throw;
        }
    }

    public static async Task Until(Func<bool> condition) => await Until(() => Task.FromResult(condition()));

    public static async Task Until(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!await condition())
            await Task.Delay(20, timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        FixtureReadinessDiagnostics.Snapshot(this, "before-stop");
        Http.Dispose();
        try
        {
            await App.StopAsync();
        }
        finally
        {
            FixtureReadinessDiagnostics.Snapshot(this, "after-stop");
            await App.DisposeAsync();
            if (!Regex.IsMatch(Path.GetFileName(storage), "^TaskRite_TestHost_[a-f0-9]{32}$")
                || !string.Equals(
                    Path.GetDirectoryName(Path.GetFullPath(storage)),
                    Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unowned root");
            Directory.Delete(storage, true);
        }
    }

    internal sealed class DeliverySink : IEmailDeliveryService, INotificationDeliveryService
    {
        public ConcurrentQueue<Guid> Notifications { get; } = new();
        public int Emails, Failures;
        public volatile bool Fail;

        public Task SendEmailAsync(
            string recipient,
            string subject,
            string body,
            bool isHtml = false,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Emails);
            return Task.CompletedTask;
        }

        public Task SendNotificationAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                Interlocked.Increment(ref Failures);
                throw new IOException("Synthetic receiver failure");
            }
            Notifications.Enqueue(message.MessageId);
            return Task.CompletedTask;
        }
    }
}
