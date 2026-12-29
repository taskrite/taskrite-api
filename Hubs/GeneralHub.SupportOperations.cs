using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Hubs;

public partial class GeneralHub
{
    private async Task ClearSupportReplyPresence()
    {
        if (Context.GetHttpContext() is not { } http || !SupportOperationsSettings.IsEnabled(http.RequestServices.GetRequiredService<IConfiguration>()))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await http.RequestServices.GetRequiredService<SupportReplyPresenceStore>().ClearAsync(UserId, Context.ConnectionId, timeout.Token);
        }
        catch (Exception) { _logger.LogWarning("Support reply presence disconnect cleanup deferred to TTL."); }
    }

    // No groups or recipient IDs supplied by clients. Presence is advisory; each read/write authorizes afresh.
    public async Task<bool> SupportReplyPresence(int productId, int ticketId, bool? composing)
    {
        var services = Context.GetHttpContext()!.RequestServices;
        if (Context.User?.IsInRole("system_admin") != false || UserId <= 0
            || !SupportOperationsSettings.IsEnabled(services.GetRequiredService<IConfiguration>()))
            throw new HubException("support_presence_unavailable");
        var cancellationToken = Context.ConnectionAborted;
        if (!services.GetRequiredService<IEntitlementService>().IsEntitlementAvailable
            || !await services.GetRequiredService<IAuthSessionValidator>().IsActiveAsync(Context.User, cancellationToken))
            throw new HubException("support_presence_unavailable");
        return await services.GetRequiredService<SupportReplyPresenceStore>()
                .UpdateAsync(productId, ticketId, UserId, Context.ConnectionId, composing, cancellationToken)
            ?? throw new HubException("support_presence_unavailable");
    }
}
