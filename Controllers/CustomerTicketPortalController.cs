using System.Collections.Frozen;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Application.Security.RateLimiting;

namespace TaskRite.Api.Controllers;

/// <summary>
/// Ticket portal for external customers. There is no login: the secret access key in the link identifies the
/// customer, so every action is rate limited per key and address before anything else happens.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/customer-ticket-portal/{accessKey}")]
public sealed class CustomerTicketPortalController : ControllerBase
{
    private static readonly FrozenDictionary<string, (int MaxAttempts, TimeSpan Window)> RateLimits = new Dictionary<string, (int, TimeSpan)>
    {
        [RateLimitPolicyNames.CustomerPortalSession] = (60, TimeSpan.FromMinutes(1)),
        [RateLimitPolicyNames.CustomerPortalCreateTicket] = (10, TimeSpan.FromMinutes(10)),
        [RateLimitPolicyNames.CustomerPortalSendMessage] = (20, TimeSpan.FromMinutes(10)),
        [RateLimitPolicyNames.CustomerPortalUpload] = (30, TimeSpan.FromMinutes(10)),
        [RateLimitPolicyNames.CustomerPortalDownload] = (120, TimeSpan.FromMinutes(10))
    }.ToFrozenDictionary();

    private readonly ICustomerTicketPortalService _portalService;
    private readonly IDistributedRateLimiter _rateLimiter;

    public CustomerTicketPortalController(ICustomerTicketPortalService portalService, IDistributedRateLimiter rateLimiter)
    {
        _portalService = portalService;
        _rateLimiter = rateLimiter;
    }

    [HttpGet]
    public async Task<IActionResult> GetPortalSession([FromRoute] string accessKey, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalSession, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;

        var result = await _portalService.GetPortalSessionAsync(accessKey, cancellationToken);
        return ToPortalResult(result, CustomerTicketPortalProjection.ToPortalSession);
    }

    [HttpPost("tickets")]
    public async Task<IActionResult> CreateTicket([FromRoute] string accessKey, [FromBody] CreatePortalTicketRequest request, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalCreateTicket, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;

        var result = await _portalService.CreateTicketAsync(accessKey, request, cancellationToken);
        return ToPortalResult(result, CustomerTicketPortalProjection.ToPortalTicket);
    }

    // Full public conversation of one ticket; the session read only carries the latest messages per ticket.
    [HttpGet("tickets/{ticketKey}")]
    public Task<IActionResult> GetTicket([FromRoute] string accessKey, [FromRoute] string ticketKey, CancellationToken cancellationToken)
        => RunOnTicketAsync(RateLimitPolicyNames.CustomerPortalSession, accessKey, ticketKey,
            ticketId => _portalService.GetTicketAsync(accessKey, ticketId, cancellationToken), cancellationToken);

    // {ticketKey} is the ticket's reference code (e.g. 7KQ2M9XD); legacy numeric ids are still accepted.
    [HttpPost("tickets/{ticketKey}/messages")]
    public Task<IActionResult> SendMessage([FromRoute] string accessKey, [FromRoute] string ticketKey, [FromBody] CreateTicketMessageRequest request, CancellationToken cancellationToken)
        => RunOnTicketAsync(RateLimitPolicyNames.CustomerPortalSendMessage, accessKey, ticketKey,
            ticketId => _portalService.SendMessageAsync(accessKey, ticketId, request, cancellationToken), cancellationToken);

    [HttpPost("tickets/{ticketKey}/resolve")]
    public Task<IActionResult> ResolveTicket([FromRoute] string accessKey, [FromRoute] string ticketKey, CancellationToken cancellationToken)
        => RunOnTicketAsync(RateLimitPolicyNames.CustomerPortalSendMessage, accessKey, ticketKey,
            ticketId => _portalService.ResolveTicketAsync(accessKey, ticketId, cancellationToken), cancellationToken);

    [HttpPost("tickets/{ticketKey}/reopen")]
    public Task<IActionResult> ReopenTicket([FromRoute] string accessKey, [FromRoute] string ticketKey, CancellationToken cancellationToken)
        => RunOnTicketAsync(RateLimitPolicyNames.CustomerPortalSendMessage, accessKey, ticketKey,
            ticketId => _portalService.ReopenTicketAsync(accessKey, ticketId, cancellationToken), cancellationToken);

    [HttpGet("attachments/policy")]
    public async Task<IActionResult> GetAttachmentPolicy([FromRoute] string accessKey, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalSession, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;
        return this.ToTicketingResult(await attachments.GetPortalPolicyAsync(accessKey, cancellationToken));
    }

    /// <summary>Uploads a file to share. Pass ?ticket={ticketKey} for an existing ticket, or omit it for a new ticket.</summary>
    [HttpPost("attachments")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CustomerTicketAttachmentHttp.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = CustomerTicketAttachmentHttp.RequestLimit)]
    public async Task<IActionResult> UploadAttachment([FromRoute] string accessKey, [FromQuery(Name = "ticket")] string? ticketKey, [FromForm] IFormFile? file,
        [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalUpload, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;
        if (file == null || file.Length == 0)
            return BadRequest(new { message = CustomerTicketAttachmentRules.ErrorEmpty });

        int? ticketId = null;
        if (!string.IsNullOrWhiteSpace(ticketKey))
        {
            ticketId = await _portalService.ResolvePortalTicketIdAsync(accessKey, ticketKey, cancellationToken);
            if (ticketId == null)
                return TicketNotFound();
        }

        var upload = await CustomerTicketAttachmentHttp.ToUploadAsync(file, cancellationToken);
        return this.ToTicketingResult(await attachments.UploadForPortalAsync(accessKey, ticketId, upload, cancellationToken));
    }

    [HttpGet("attachments/{key}")]
    public async Task<IActionResult> DownloadAttachment([FromRoute] string accessKey, [FromRoute] string key, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalDownload, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;
        var result = await attachments.DownloadForPortalAsync(accessKey, key, cancellationToken);
        return result.Succeeded && result.Value != null ? CustomerTicketAttachmentHttp.File(this, result.Value) : this.ToTicketingError(result);
    }

    [HttpDelete("attachments/{key}")]
    public async Task<IActionResult> DeleteAttachment([FromRoute] string accessKey, [FromRoute] string key, [FromServices] ICustomerTicketAttachmentService attachments, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(RateLimitPolicyNames.CustomerPortalUpload, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;
        return this.ToTicketingResult(await attachments.DeleteForPortalAsync(accessKey, key, cancellationToken));
    }

    /// <summary>Checks the rate limit, finds the ticket behind the key, and only then runs the action on it.</summary>
    private async Task<IActionResult> RunOnTicketAsync(
        string policyName, string accessKey, string ticketKey, Func<int, Task<OperationResult<CustomerTicketDetailDto>>> action, CancellationToken cancellationToken)
    {
        var refusal = await CheckRateLimitAsync(policyName, accessKey, cancellationToken);
        if (refusal != null)
            return refusal;

        var ticketId = await _portalService.ResolvePortalTicketIdAsync(accessKey, ticketKey, cancellationToken);
        if (ticketId == null)
            return TicketNotFound();

        return ToPortalResult(await action(ticketId.Value), CustomerTicketPortalProjection.ToPortalTicket);
    }

    /// <summary>Counts the request and returns the 429 answer, or null when it may continue.</summary>
    private async Task<IActionResult?> CheckRateLimitAsync(string policyName, string accessKey, CancellationToken cancellationToken)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var (maxAttempts, window) = RateLimits[policyName];
        var decision = await _rateLimiter.ConsumeAsync(
            policyName,
            new[]
            {
                new RateLimitDimension("accessKey", accessKey),
                new RateLimitDimension("ip", clientIp)
            },
            maxAttempts,
            window,
            cancellationToken);
        if (decision.IsAllowed)
            return null;

        Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString();
        return StatusCode(StatusCodes.Status429TooManyRequests, new { message = $"Too many requests. Retry after {decision.RetryAfterSeconds} seconds." });
    }

    private IActionResult TicketNotFound() => NotFound(new { message = "Ticket not found." });

    // The portal never serializes internal DTOs: they carry sequential ticket, message, customer and product ids.
    // ToTicketingResult is only for payloads without them (attachment policy, attachment metadata, booleans).
    private IActionResult ToPortalResult<T, TPortal>(OperationResult<T> result, Func<T, TPortal> project)
        => result.Succeeded && result.Value != null ? Ok(project(result.Value)) : this.ToTicketingError(result);
}
