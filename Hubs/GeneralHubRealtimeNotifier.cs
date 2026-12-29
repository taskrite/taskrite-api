using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

/// <summary>Binds <see cref="IRealtimeNotifier"/> to <see cref="GeneralHub"/>.</summary>
public sealed class GeneralHubRealtimeNotifier(IHubContext<GeneralHub> hub) : IRealtimeNotifier
{
    public IHubClients Clients => hub.Clients;
}
