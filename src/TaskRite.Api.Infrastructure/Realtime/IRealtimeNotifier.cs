using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Infrastructure.Realtime;

/// <summary>
/// Sends realtime events to connected clients without depending on the concrete SignalR hub type, so
/// services that publish events can live outside the web project. The web host binds it to the
/// application hub; every send still goes through that hub's lifetime manager, which rechecks each
/// recipient's authority before delivery.
/// </summary>
public interface IRealtimeNotifier
{
    IHubClients Clients { get; }
}
