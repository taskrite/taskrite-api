using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

public sealed class ChatPresenceBroadcaster(ChatPresenceStore store, IHubContext<GeneralHub> hub,
    ILogger<ChatPresenceBroadcaster> logger, IClusterPresence? cluster = null) : IPresenceBroadcaster
{
    public async Task PublishAsync(IEnumerable<PresenceChange> changes)
    {
        foreach (var change in changes)
        {
            try
            {
                // An instance only sees its own connections: "offline" here may still be online elsewhere.
                if (cluster != null && !await ShouldAnnounceAsync(change))
                    continue;
                await AnnounceAsync(hub.Clients, await store.GetActiveConversationIdsAsync(change.UserId), change);
            }
            catch (Exception ex)
            {
                logger.LogWarning("FailureType={FailureType} Presence broadcast failed for user {UserId}", FailureCode.Of(ex), change.UserId);
            }
        }
    }

    internal static async Task AnnounceAsync(IHubClients<IClientProxy> clients, IEnumerable<int> groupIds, PresenceChange change)
    {
        foreach (var id in groupIds)
            await clients.Group(SignalRGroupNames.Chat(id)).SendAsync(change.IsOnline ? "UserOnline" : "UserOffline", change);
    }

    private async Task<bool> ShouldAnnounceAsync(PresenceChange change)
    {
        try
        {
            await cluster!.MarkAsync(change);
            return change.IsOnline || !(await cluster.OnlineElsewhereAsync([change.UserId])).Contains(change.UserId);
        }
        catch (Exception ex)
        {
            // Presence is advisory: without the cluster view, fall back to this instance's view.
            logger.LogWarning("FailureType={FailureType} Cluster presence unavailable for user {UserId}", FailureCode.Of(ex), change.UserId);
            return true;
        }
    }
}
