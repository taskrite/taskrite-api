using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.Serialization;

namespace TaskRite.Api.Extensions;

/// <summary>SignalR, presence and the backplane that connects several API instances.</summary>
public static class RealtimeExtensions
{
    internal static IServiceCollection AddTaskRiteRealtime(this IServiceCollection services, IConfiguration configuration)
    {
        var redisBackplane = RealtimeBackplane.IsRedis(configuration);
        // Hybrid-clock revisions only when several instances emit presence events.
        services.AddSingleton(_ => new ChatPresenceRegistry(redisBackplane ? TimeProvider.System : null));
        services.AddSingleton<ChatPresenceStore>();
        services.AddSingleton<ChatPresenceBroadcaster>();
        services.AddSingleton<IPresenceBroadcaster>(sp => sp.GetRequiredService<ChatPresenceBroadcaster>());
        services.AddSignalR(hubOptions =>
        {
            hubOptions.MaximumReceiveMessageSize = 1024 * 1024;
            hubOptions.AddFilter<SessionAuthorizationHubFilter>();
        }).AddJsonProtocol(options => BusinessTimestampJson.Configure(options.PayloadSerializerOptions));
        services.AddSingleton<RealtimeSingleInstanceLease>();
        services.AddSingleton<IRealtimeTopologyGuard>(sp => sp.GetRequiredService<RealtimeSingleInstanceLease>());
        services.AddHostedService(sp => sp.GetRequiredService<RealtimeSingleInstanceLease>());
        services.AddSingleton<IRealtimeGroupAuthorization, RealtimeGroupAuthorization>();
        services.AddSingleton<RealtimeInstance>();
        services.AddSingleton<ISessionRevocationListener, RealtimeSessionRevocationListener>();
        if (redisBackplane)
        {
            services.AddSingleton(RealtimeRedisOptions.Read(configuration));
            services.AddSingleton<RealtimeRedisConnection>();
            services.AddSingleton<RedisRealtimeBus>();
            services.AddSingleton<IRealtimeBus>(sp => sp.GetRequiredService<RedisRealtimeBus>());
            services.AddHostedService(sp => sp.GetRequiredService<RedisRealtimeBus>());
            services.AddSingleton<IClusterPresence, RedisClusterPresence>();
            services.AddHostedService<RedisPresenceSweeper>();
            services.AddHealthChecks().AddCheck<RealtimeRedisHealthCheck>("realtime-redis", HealthStatus.Degraded, tags: new[] { "ready" });
        }
        else
        {
            services.AddSingleton<IRealtimeBus, InProcessRealtimeBus>();
            services.AddSingleton<IClusterPresence, InProcessClusterPresence>();
        }
        services.AddSingleton<RevocableHubLifetimeManager>();
        services.AddSingleton<HubLifetimeManager<GeneralHub>>(sp => sp.GetRequiredService<RevocableHubLifetimeManager>());
        services.AddSingleton<IRealtimeMembershipRevoker>(sp => sp.GetRequiredService<RevocableHubLifetimeManager>());
        services.AddSingleton<IRealtimeNotifier, GeneralHubRealtimeNotifier>();
        services.AddSingleton<IUserIdProvider, NameUserIdProvider>();

        return services;
    }
}
