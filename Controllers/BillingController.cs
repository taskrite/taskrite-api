using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public sealed class BillingController : ControllerBase
{
    private readonly IBillingService _billingService;

    public BillingController(IBillingService billingService)
    {
        _billingService = billingService;
    }

    [HttpPost("change-plan")]
    public async Task<IActionResult> ChangePlan([FromBody] ChangePlanRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _billingService.ChangeCurrentPlanAsync(request, cancellationToken);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid token", forbiddenMessage: "Forbidden", notFoundMessage: "Not found", validationMessage: "Invalid request", serverErrorMessage: "Server error");
    }

    [AllowAnonymous]
    [HttpPost("payment-callback")]
    public async Task<IActionResult> PaymentCallback([FromBody] BillingPaymentCallbackRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _billingService.CompletePaymentCallbackAsync(request, cancellationToken);
        return this.ToActionResult(result, forbiddenMessage: "Forbidden", notFoundMessage: "Not found", validationMessage: "Invalid request", serverErrorMessage: "Server error");
    }

    [HttpGet("current")]
    public async Task<IActionResult> GetCurrent(CancellationToken cancellationToken)
    {
        var result = await _billingService.GetCurrentAsync(cancellationToken);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid token", forbiddenMessage: "Forbidden", notFoundMessage: "Not found", serverErrorMessage: "Server error");
    }
}
