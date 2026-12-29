using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.SqlClient.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace TaskRite.Api.Infrastructure.Common.Observability;

// Provider diagnostics cover raw SqlCommand and Dapper without reading command text,
// parameters, connection strings or exception messages. Opt-in, independent of /metrics access.
public sealed class SqlPerformanceObserver(TaskRiteMetrics metrics, IConfiguration configuration)
    : IHostedService, IDisposable, IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    private const int MaxPendingOperations = 8192;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(5);

    public bool Enabled { get; } = configuration.GetValue<bool>("Observability:Sql:Enabled");
    private readonly ConcurrentDictionary<Guid, Pending> _pending = new();
    private readonly object _subscriptionsLock = new();
    private readonly List<IDisposable> _subscriptions = [];
    private IDisposable? _all;
    private Timer? _cleanup;
    private int _slots;
    private bool _disposed;
    private sealed record Pending(bool Command, long Started, SqlRequestMeasurement? Request);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Enabled)
        {
            _all = DiagnosticListener.AllListeners.Subscribe(this);
            _cleanup = new Timer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public SqlRequestMeasurement? BeginRequest() => Enabled ? new SqlRequestMeasurement() : null;

    public void OnNext(DiagnosticListener listener)
    {
        if (!Enabled || listener.Name != "SqlClientDiagnosticListener")
            return;
        lock (_subscriptionsLock)
        {
            if (!_disposed)
                _subscriptions.Add(listener.Subscribe(this, IsObservedEvent));
        }
    }

    private static bool IsObservedEvent(string name) => name is
        SqlClientCommandBefore.Name or SqlClientCommandAfter.Name or SqlClientCommandError.Name or
        SqlClientConnectionOpenBefore.Name or SqlClientConnectionOpenAfter.Name or SqlClientConnectionOpenError.Name;

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (!Enabled)
            return;
        // Strongly typed 6.x payloads avoid reflection, serialization and SQL text allocation.
        switch (value.Value)
        {
            case SqlClientCommandBefore e:
                Begin(e.OperationId, true);
                break;
            case SqlClientConnectionOpenBefore e:
                Begin(e.OperationId, false);
                break;
            case SqlClientCommandAfter e:
                End(e.OperationId, null);
                break;
            case SqlClientConnectionOpenAfter e:
                End(e.OperationId, null);
                break;
            case SqlClientCommandError e:
                End(e.OperationId, e.Exception);
                break;
            case SqlClientConnectionOpenError e:
                End(e.OperationId, e.Exception);
                break;
        }
    }

    private void Begin(Guid id, bool command)
    {
        // Hard bound plus expiry protects the process if an external provider loses an end event.
        if (Interlocked.Increment(ref _slots) > MaxPendingOperations)
        {
            Interlocked.Decrement(ref _slots);
            metrics.RecordSqlTelemetryDrop();
            return;
        }
        if (!_pending.TryAdd(id, new(command, Stopwatch.GetTimestamp(), SqlRequestMeasurement.Current)))
            Interlocked.Decrement(ref _slots);
    }

    private void End(Guid id, Exception? error)
    {
        if (!_pending.TryRemove(id, out var pending))
            return;
        Interlocked.Decrement(ref _slots);
        var duration = Stopwatch.GetElapsedTime(pending.Started).TotalMilliseconds;
        metrics.RecordSqlOperation(pending.Command, duration, error);
        pending.Request?.Record(pending.Command, duration, error is not null);
    }

    private void Sweep()
    {
        foreach (var (id, operation) in _pending)
        {
            if (Stopwatch.GetElapsedTime(operation.Started) <= PendingLifetime || !_pending.TryRemove(id, out _))
                continue;
            Interlocked.Decrement(ref _slots);
            metrics.RecordSqlTelemetryDrop();
        }
    }

    public void OnCompleted() { }
    public void OnError(Exception error) { } // Never propagate diagnostics errors into application SQL.

    public void Dispose()
    {
        lock (_subscriptionsLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _all?.Dispose();
            _cleanup?.Dispose();
            foreach (var subscription in _subscriptions)
                subscription.Dispose();
            _subscriptions.Clear();
        }
        _pending.Clear();
    }
}
