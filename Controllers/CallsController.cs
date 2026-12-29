using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Calls;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/calls")]
public sealed class CallsController(CallRegistry calls, ICallAccess access, IDistributedRateLimiter limiter) : ControllerBase
{
    [HttpGet("availability")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Availability() => Ok(calls.Availability);

    public record CredentialRequest(string ConnectionId);
    public record LeaveRequest(string ConnectionId, Guid JoinId);

    [HttpPost("{id:guid}/leave")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Leave(Guid id, LeaveRequest request, CancellationToken ct)
    {
        Response.Headers["Cache-Control"] = "no-store, private";
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var user) || user <= 0)
            return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.ConnectionId) || request.ConnectionId.Length > 128 || request.JoinId == Guid.Empty)
            return BadRequest();
        var rate = await limiter.ConsumeAsync("calls-leave", new[] { new RateLimitDimension("user", user.ToString()) }, 60, TimeSpan.FromMinutes(1), ct);
        if (!rate.IsAllowed || rate.StoreUnavailable)
            return StatusCode(429);
        // A revoked workspace member may still release their own exact old endpoint.
        // Never accept a user id from the request, and never release a newer join/resumed connection.
        await calls.ReleaseGroupAsync(id, user, request.ConnectionId, request.JoinId);
        return NoContent();
    }

    [HttpPost("{id:guid}/credentials")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Credentials(Guid id, CredentialRequest request, CancellationToken ct)
    {
        Response.Headers["Cache-Control"] = "no-store, private";
        Response.Headers["Pragma"] = "no-cache";
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var user))
            return Unauthorized();
        var rate = await limiter.ConsumeAsync("calls-credentials", new[] { new RateLimitDimension("user", user.ToString()) }, 20, TimeSpan.FromMinutes(1), ct);
        if (!rate.IsAllowed || rate.StoreUnavailable)
            return StatusCode(429);
        try
        {
            var conversation = calls.Conversation(id, user);
            await access.ReadAsync(conversation.GroupId, conversation.ProductId, conversation.AccountId, user, ct);
            return Ok(await calls.CredentialsAsync(id, user, request.ConnectionId, ct));
        }
        catch (HubException ex) when (ex.Message.StartsWith("CALL_UNAVAILABLE:"))
        {
            return StatusCode(503, new { code = calls.Availability.Reason });
        }
        catch (HubException)
        {
            return StatusCode(403, new { message = "Call information is not available." });
        }
    }
}
