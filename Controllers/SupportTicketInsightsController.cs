using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportTickets;

namespace TaskRite.Api.Controllers;

/// <summary>Requester history and followers for one support ticket. Access mirrors ticket read access.</summary>
[ApiController]
[Route("api/products/{productId}/tickets/{ticketId}")]
[Authorize]
public sealed class SupportTicketInsightsController : ControllerBase
{
    private readonly ISupportTicketInsightService _service;

    public SupportTicketInsightsController(ISupportTicketInsightService service) => _service = service;

    [HttpGet("requester-history")]
    public async Task<IActionResult> GetRequesterHistory(int productId, int ticketId)
        => Map(await _service.GetRequesterHistoryAsync(productId, ticketId, HttpContext.RequestAborted));

    [HttpGet("followers")]
    public async Task<IActionResult> GetFollowers(int productId, int ticketId)
        => Map(await _service.GetFollowersAsync(productId, ticketId, HttpContext.RequestAborted));

    [HttpPut("followers/me")]
    public async Task<IActionResult> Follow(int productId, int ticketId)
        => Map(await _service.SetFollowingAsync(productId, ticketId, true, HttpContext.RequestAborted));

    [HttpDelete("followers/me")]
    public async Task<IActionResult> Unfollow(int productId, int ticketId)
        => Map(await _service.SetFollowingAsync(productId, ticketId, false, HttpContext.RequestAborted));

    private IActionResult Map<T>(OperationResult<T> result) => result.Succeeded ? Ok(result.Value) : result.ErrorType switch
    {
        OperationErrorType.Unauthorized => Unauthorized(),
        OperationErrorType.Forbidden => Forbid(),
        OperationErrorType.NotFound => NotFound(),
        OperationErrorType.ServiceUnavailable => StatusCode(503, new { message = result.Message }),
        _ => StatusCode(500, new { message = "Support ticket insight request failed" })
    };
}
