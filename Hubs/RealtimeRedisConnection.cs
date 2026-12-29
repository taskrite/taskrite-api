using StackExchange.Redis;

namespace TaskRite.Api.Hubs;

public sealed class RealtimeRedisConnection(RealtimeRedisOptions options) : IAsyncDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() =>
    {
        var config = ConfigurationOptions.Parse(options.ConnectionString);
        config.AbortOnConnectFail = false; // keep retrying in the background; callers fail fast meanwhile
        config.ClientName ??= "taskrite-realtime";
        return ConnectionMultiplexer.ConnectAsync(config);
    });

    public async Task<IConnectionMultiplexer> GetAsync() => await _connection.Value;

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated)
            await (await _connection.Value).DisposeAsync();
    }
}
