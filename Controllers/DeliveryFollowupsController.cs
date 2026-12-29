using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Common.Middleware;
using TaskRite.Api.Infrastructure.DeliveryControl;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, Route("api/products/{productId:int}/delivery-control/follow-ups")]
public sealed class DeliveryFollowupsController(DeliveryFollowupService service) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> List(int productId, [FromQuery] string workType, [FromQuery] int workId, CancellationToken ct)
        => Run(() => service.ListAsync(productId, workType, workId, ct));

    [HttpPost]
    public Task<IActionResult> Create(int productId, [FromBody] CreateDeliveryFollowup request, CancellationToken ct)
        => Run(() => service.CreateAsync(productId, request, ct));

    [HttpPost("{id:int}/remind")]
    public Task<IActionResult> Remind(int productId, int id, [FromBody] DeliveryFollowupAction request, CancellationToken ct)
        => Run(() => service.ActAsync(productId, id, "remind", request, ct));

    [HttpPost("{id:int}/answer")]
    public Task<IActionResult> Answer(int productId, int id, [FromBody] DeliveryFollowupAction request, CancellationToken ct)
        => Run(() => service.ActAsync(productId, id, "answer", request, ct));

    [HttpPost("{id:int}/cancel")]
    public Task<IActionResult> Cancel(int productId, int id, [FromBody] DeliveryFollowupAction request, CancellationToken ct)
        => Run(() => service.ActAsync(productId, id, "cancel", request, ct));

    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (DeliveryFollowupException ex)
        {
            if (ex.StatusCode == StatusCodes.Status429TooManyRequests)
                Response.Headers.RetryAfter = "3600";
            return StatusCode(ex.StatusCode, new { code = ex.Message });
        }
        catch (NotificationOutboxUnavailableException)
        {
            AdminErrorEventCaptureMiddleware.MarkExpectedUnavailable(HttpContext);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { code = "notification_outbox_unavailable" });
        }
    }
}
