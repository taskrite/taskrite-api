using System.Data;
using System.Data.Common;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Hosting;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Hubs;

public interface IRealtimeTopologyGuard { Task EnsureAsync(CancellationToken cancellationToken); }

// Existing presence/call state is process-local. Enforce that boundary in SaaS,
// rather than trusting an operator replica-count flag or silently missing peers.
// A lock that belongs to a database session requires no schema migration or Redis.
// Deployment:MultiInstance=true (which requires the Redis backplane, see ScaleOutPrerequisites)
// is the explicit opt-out: presence and realtime delivery are then cluster-wide.
public sealed class RealtimeSingleInstanceLease(IConfiguration configuration) : IHostedService, IRealtimeTopologyGuard, IAsyncDisposable
{
    private const string Resource = "TaskRite:SaaS:Realtime:SingleInstance:v1";
    private readonly bool _required = DeploymentSettings.IsSaaS(configuration)
        && !ScaleOutPrerequisites.IsMultiInstance(configuration);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DbConnection? _connection;
    private bool _stopped;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_required)
            await AcquireAsync(cancellationToken);
    }

    private async Task AcquireAsync(CancellationToken cancellationToken)
    {
        var connection = TaskRiteDatabase.From(configuration).CreateDedicatedConnection();
        try
        {
            await connection.OpenAsync(cancellationToken);
            await LockAsync(connection, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        _connection = connection;
    }

    private static async Task LockAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (!await connection.TryLockSessionAsync(Resource, cancellationToken))
            throw new InvalidOperationException("SaaS realtime supports one API instance per database. Another instance holds the realtime lease.");
    }

    /// <summary>
    /// Confirms that this instance still holds the lease. After a lost connection the lease is taken again, which
    /// succeeds only while no other instance holds it; until then every call fails.
    /// </summary>
    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (!_required)
            return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_stopped)
                throw new InvalidOperationException("Realtime instance lease unavailable.");
            if (await IsHeldAsync(cancellationToken))
                return;
            await ReleaseConnectionAsync();
            await AcquireAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> IsHeldAsync(CancellationToken cancellationToken)
    {
        if (_connection?.State != ConnectionState.Open)
            return false;
        try
        {
            return await _connection.HoldsSessionLockAsync(Resource, cancellationToken);
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task ReleaseConnectionAsync()
    {
        if (_connection == null)
            return;
        await _connection.DisposeAsync();
        _connection = null;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _stopped = true;
            await ReleaseConnectionAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
}
