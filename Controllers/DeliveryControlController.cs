using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/products/{productId}/delivery-control")]
[Authorize]
public sealed class DeliveryControlController : ControllerBase
{
    private const string DecisionTrackingUnavailableCode = "decision_tracking_unavailable";
    private readonly IDeliveryControlService _service;

    public DeliveryControlController(IDeliveryControlService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> Get(
        int productId,
        [FromQuery] DeliveryControlRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _service.GetAsync(productId, request, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException)
        {
            return BadRequest(new
            {
                code = "invalid_delivery_filter",
                message = "Invalid delivery filter."
            });
        }
        catch (NotSupportedException ex) when (ex.Message == DecisionTrackingUnavailableCode)
        {
            return UnprocessableEntity(new { code = DecisionTrackingUnavailableCode });
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("denied", StringComparison.OrdinalIgnoreCase))
        {
            return Forbid();
        }
    }
}
