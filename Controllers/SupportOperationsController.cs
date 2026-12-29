using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Application.SupportOperations.Models;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/support-operations")]
public sealed class SupportOperationsController(SupportOperationsStore store, IConfiguration config, IRealtimeNotifier hub) : ControllerBase
{
    [HttpGet("preferences")]
    public Task<IActionResult> Preferences(CancellationToken ct)
        => Run(async userId => await store.GetPreferencesAsync(userId, ct));

    [HttpPut("preferences")]
    public Task<IActionResult> SetPreferences(SupportNotificationPreference[] input, CancellationToken ct)
        => Run(async userId =>
        {
            await store.SetPreferencesAsync(userId, input, ct);
            await hub.Clients.User(userId.ToString()).SendAsync("SupportNotificationsChanged", new { }, ct);
            return new { updated = true };
        });

    [HttpPut("products/{productId:int}/sla-policy")]
    public Task<IActionResult> SetPolicy(int productId, SupportEscalationPolicy input, CancellationToken ct)
        => Run(async userId => new { version = await store.SetPolicyAsync(productId, userId, input, ct) });

    [HttpGet("products/{productId:int}/sla-policy")]
    public Task<IActionResult> GetPolicy(int productId, CancellationToken ct)
        => Run(async userId => await store.GetPolicyAsync(productId, userId, ct));

    [HttpGet("products/{productId:int}/tickets/{ticketId:int}/sla")]
    public Task<IActionResult> Sla(int productId, int ticketId, CancellationToken ct)
        => Run(async userId => await store.GetSlaEventsAsync(productId, ticketId, userId, ct));

    // Support settings belong to a member of the product; a system administrator's id is from another user table.
    private int CurrentUserId()
        => !User.IsInRole("system_admin") && int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0
            ? id
            : throw new SupportOperationException(403, "support_scope_unavailable");

    private async Task<IActionResult> Run<T>(Func<int, Task<T>> work)
    {
        try
        {
            if (!SupportOperationsSettings.IsEnabled(config))
                return NotFound();
            return Ok(await work(CurrentUserId()));
        }
        catch (SupportOperationException e)
        {
            return StatusCode(e.Status, new { error = e.Message });
        }
    }
}
