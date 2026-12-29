using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
namespace TaskRite.Api.Hubs;

// Control metadata only. This event grants no access and carries no task/ticket data.
internal static class DashboardAccessNotifications
{
    internal static async Task PublishAsync(HttpContext? context, int productId, int? userId = null)
    {
        var hub = context?.RequestServices.GetService<IHubContext<GeneralHub>>();
        if (hub is null)
            return;
        try
        {
            var clients = userId.HasValue ? hub.Clients.User(userId.Value.ToString(CultureInfo.InvariantCulture)) : hub.Clients.Group(SignalRGroupNames.Product(productId));
            await clients.SendAsync("DashboardAccessChanged", new { ProductId = productId }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            context?.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("DashboardAccessNotifications").LogWarning("Dashboard authorization invalidation delivery failed. FailureType={FailureType}", FailureCode.Of(exception));
        }
    }
}
