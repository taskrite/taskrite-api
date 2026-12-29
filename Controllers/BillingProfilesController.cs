using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/billing")]
public sealed class BillingProfilesController : ControllerBase
{
    private readonly ICheckoutService _checkoutService;

    public BillingProfilesController(ICheckoutService checkoutService)
    {
        _checkoutService = checkoutService;
    }

    [HttpGet("profiles")]
    public async Task<IActionResult> GetProfiles(CancellationToken cancellationToken)
    {
        var result = await _checkoutService.GetBillingProfilesAsync(cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpGet("profiles/{id:long}")]
    public async Task<IActionResult> GetProfile(long id, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.GetBillingProfileAsync(id, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Billing profile not found.");
    }

    [HttpPost("profiles")]
    public async Task<IActionResult> CreateProfile([FromBody] BillingProfileRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.CreateBillingProfileAsync(request, cancellationToken);
        return this.ToActionResult(result, validationMessage: "Invalid billing profile.", successStatusCode: StatusCodes.Status201Created);
    }

    [HttpPut("profiles/{id:long}")]
    public async Task<IActionResult> UpdateProfile(long id, [FromBody] BillingProfileRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.UpdateBillingProfileAsync(id, request, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Billing profile not found.", validationMessage: "Invalid billing profile.");
    }

    [HttpDelete("profiles/{id:long}")]
    public async Task<IActionResult> DeleteProfile(long id, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.DeleteBillingProfileAsync(id, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Billing profile not found.");
    }

    [HttpPut("profiles/{id:long}/default")]
    public async Task<IActionResult> SetDefaultProfile(long id, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.SetDefaultBillingProfileAsync(id, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Billing profile not found.");
    }

    [HttpGet("payment-providers")]
    public async Task<IActionResult> GetPaymentProviders(CancellationToken cancellationToken)
    {
        var result = await _checkoutService.GetPaymentProvidersAsync(cancellationToken);
        return this.ToActionResult(result);
    }
}
