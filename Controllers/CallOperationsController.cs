using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Infrastructure.Calls;

namespace TaskRite.Api.Controllers;

// Platform-only account-wide diagnostics: tenant admins and regular users must never see shared usage.
[Authorize(Roles = "system_admin")]
[ApiController]
[Route("api/admin/calls")]
public sealed class CallOperationsController(CallQuotaPolicy quota, CallRegistry calls, CallOptions options) : ControllerBase
{
    [HttpGet("status")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Status() => Ok(new { quota = quota.Status(), activeCalls = calls.ActiveCount, maxConcurrentCalls = options.MaxConcurrent, singleInstanceOnly = true });

    public record ManualAvailabilityRequest(bool? Disabled);

    [HttpPost("availability")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> SetAvailability(ManualAvailabilityRequest request)
    {
        if (request.Disabled is not { } disabled)
            return BadRequest(new { code = "disabled_required" });
        quota.SetManualDisabled(disabled);
        await calls.EnforceAvailabilityAsync();
        return Status();
    }
}
