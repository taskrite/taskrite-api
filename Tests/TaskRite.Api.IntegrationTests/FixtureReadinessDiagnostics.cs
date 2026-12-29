using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Auth;

namespace TaskRite.Api.IntegrationTests;

// Passive fixture-only diagnostics. No credentials, bearer/fingerprint values,
// SQL command text or configuration values are emitted. No readiness state is set.
internal sealed class FixtureReadinessDiagnostics : ILoggerProvider, IObserver<DiagnosticListener>
{
    private readonly IDisposable all;
    private readonly List<IDisposable> subscriptions = new();
    public FixtureReadinessDiagnostics() => all = DiagnosticListener.AllListeners.Subscribe(this);
    public ILogger CreateLogger(string categoryName) => new CaptureLogger(categoryName);

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name.Contains("SqlClient", StringComparison.Ordinal))
            subscriptions.Add(value.Subscribe(new SqlErrors()));
    }

    public void OnCompleted() { }
    public void OnError(Exception error) { }

    public void Dispose()
    {
        all.Dispose();
        foreach (var s in subscriptions)
            s.Dispose();
    }

    public static void Snapshot(RuntimeHost host, string phase)
    {
        var names = new[]
        {
            "SqlConnectionWarmupService", "CdnUploadRecovery", "CdnObjectDeletionWorker", "CalendarReminderBackgroundService",
            "TaskDueDateReminderBackgroundService", "CallCleanup", "CallQuotaEnforce", "CallQuotaSync",
            "NotificationOutboxWorker"
        };
        var policy = new RefreshTokenFingerprintPolicy(host.App.Configuration);
        Console.WriteLine("FIXTURE_WORKERS:" + JsonSerializer.Serialize(new
        {
            phase,
            mode = policy.UseHmac ? "HmacV1" : "Preparation",
            policy.LegacyReadEnabled,
            states = names.ToDictionary(x => x, x => host.Registry.Status(x)),
            consumers = host.Consumers.Select(c => new { type = c.GetType().Name, c.IsConsumerActive }),
            services = host.App.Services
                .GetServices<IHostedService>()
                .Select(s => new { type = s.GetType().Name, task = (s as BackgroundService)?.ExecuteTask?.Status.ToString() })
        }));
    }

    private sealed class CaptureLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level))
                return;
            var fields = state as IEnumerable<KeyValuePair<string, object?>>;
            Console.WriteLine("FIXTURE_LOG:" + JsonSerializer.Serialize(new
            {
                category,
                level = level.ToString(),
                eventId = eventId.Id,
                template = fields?.FirstOrDefault(x => x.Key == "{OriginalFormat}").Value?.ToString(),
                failureType = fields?.FirstOrDefault(x => x.Key == "FailureType").Value?.ToString(),
                exceptionType = error?.GetType().Name
            }));
        }
    }

    private sealed class SqlErrors : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (!value.Key.Contains("CommandError", StringComparison.Ordinal))
                return;
            var p = value.Value;
            var e = p?.GetType().GetProperty("Exception")?.GetValue(p) as SqlException;
            if (e is null)
                return;
            var names = Regex.Matches(e.Message, @"(?:column|object name) '([^']+)'").Select(m => m.Groups[1].Value).ToArray();
            Console.WriteLine(
                "FIXTURE_SQL_ERROR:" + JsonSerializer.Serialize(new { number = e.Number, e.State, e.LineNumber, schemaNames = names }));
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
