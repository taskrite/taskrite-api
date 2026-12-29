using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/account-entitlements")]
public sealed class AccountEntitlementsController(IBillingService billing) : ControllerBase
{
    [HttpGet("current")]
    public async Task<IActionResult> GetCurrent(CancellationToken ct)
    {
        var result = await billing.GetCurrentEntitlementsAsync(ct);
        if (result.Succeeded)
            return Ok(result.Value);
        return result.ErrorType == OperationErrorType.Unauthorized ? Unauthorized() : NotFound();
    }
}
