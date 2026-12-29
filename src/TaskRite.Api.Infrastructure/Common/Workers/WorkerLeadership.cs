using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Hosting;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Common.Workers;

// Lets exactly one API instance run a polling worker's tick. A worker that is not the leader
// skips the tick (and still reports a healthy cycle), so readiness is unaffected on followers.
public interface IWorkerLeadership
{
    Task<bool> IsLeaderAsync(string worker, CancellationToken cancellationToken);
}

public static class WorkerLeadershipExtensions
{
    // Workers built without the service (tests, legacy constructors) behave as the only instance.
    public static Task<bool> IsLeaderOrSoleAsync(this IWorkerLeadership? leadership, string worker, CancellationToken cancellationToken)
        => leadership == null ? Task.FromResult(true) : leadership.IsLeaderAsync(worker, cancellationToken);
}

// Same technique as RealtimeSingleInstanceLease: a lock that belongs to a connection outside the
// pool, so the database releases it when the process or connection dies.
// Unlike that lease it is never fatal: failing to acquire or verify only skips the tick.
// No schema is required. Enabled by default in SaaS or with Deployment:MultiInstance;
// Workers:Leadership:Enabled overrides.
public sealed class SqlWorkerLeadership : IWorkerLeadership, IAsyncDisposable
{
    private readonly bool _enabled;
    private readonly TaskRiteDatabase? _database;
    private readonly ILogger<SqlWorkerLeadership> _logger;
    private readonly ConcurrentDictionary<string, Holder> _holders = new(StringComparer.Ordinal);

    public SqlWorkerLeadership(IConfiguration configuration, ILogger<SqlWorkerLeadership> logger)
    {
        _logger = logger;
        var saas = DeploymentSettings.IsSaaS(configuration);
        _enabled = configuration.GetValue("Workers:Leadership:Enabled", saas || ScaleOutPrerequisites.IsMultiInstance(configuration));
        if (_enabled)
            _database = TaskRiteDatabase.Find(configuration, "Default");
    }

    public static string ResourceFor(string worker) => $"TaskRite:Worker:{worker}:v1";

    public async Task<bool> IsLeaderAsync(string worker, CancellationToken cancellationToken)
    {
        if (!_enabled)
            return true;
        if (_database == null)
            return false;
        var holder = _holders.GetOrAdd(worker, _ => new Holder());
        await holder.Gate.WaitAsync(cancellationToken);
        try
        {
            if (holder.Connection is { State: ConnectionState.Open } held && await StillHoldsLockAsync(held, worker, cancellationToken))
                return true;
            await ReleaseAsync(holder);
            holder.Connection = await TryAcquireAsync(_database, worker, cancellationToken);
            return holder.Connection != null;
        }
        finally { holder.Gate.Release(); }
    }

    private async Task<bool> StillHoldsLockAsync(DbConnection connection, string worker, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.HoldsSessionLockAsync(ResourceFor(worker), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Worker leadership check failed. Worker={Worker} FailureType={FailureType}", worker, FailureCode.Of(ex));
            return false;
        }
    }

    /// <summary>Returns the open connection that owns the lock, or null when another instance has it or the database is unavailable.</summary>
    private async Task<DbConnection?> TryAcquireAsync(TaskRiteDatabase database, string worker, CancellationToken cancellationToken)
    {
        var connection = database.CreateDedicatedConnection();
        try
        {
            await connection.OpenAsync(cancellationToken);
            if (!await connection.TryLockSessionAsync(ResourceFor(worker), cancellationToken))
            {
                await connection.DisposeAsync();
                return null;
            }
            _logger.LogInformation("Worker leadership acquired. Worker={Worker}", worker);
            return connection;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await connection.DisposeAsync();
            throw;
        }
        catch (Exception ex)
        {
            await connection.DisposeAsync();
            _logger.LogWarning("Worker leadership unavailable; tick skipped. Worker={Worker} FailureType={FailureType}", worker, FailureCode.Of(ex));
            return null;
        }
    }

    private static async Task ReleaseAsync(Holder holder)
    {
        var connection = holder.Connection;
        holder.Connection = null;
        if (connection != null)
            await connection.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var holder in _holders.Values)
        {
            await holder.Gate.WaitAsync();
            try
            { await ReleaseAsync(holder); }
            finally { holder.Gate.Release(); }
        }
    }

    private sealed class Holder
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public DbConnection? Connection { get; set; }
    }
}
