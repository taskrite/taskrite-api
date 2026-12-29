using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Security.RateLimiting;
namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/workspace-accounts")]
public sealed class WorkspaceAccountsController(IWorkspaceAccountRepository repository, ICurrentUserService user, IDistributedRateLimiter limiter, IConfiguration configuration) : ControllerBase
{
    public sealed class CreateCompanyRequest
    {
        [Required, StringLength(120, MinimumLength = 2)]
        public string Name { get; init; } = "";
    }
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => !user.IsAuthenticated ? Unauthorized() : Ok(await repository.GetAsync(user.UserId, ct));
    [HttpPost]
    public async Task<IActionResult> Create(CreateCompanyRequest request, CancellationToken ct)
    {
        if (!user.IsAuthenticated)
            return Unauthorized();
        if (!DeploymentSettings.IsSaaS(configuration))
            return Forbid();
        var admission = await limiter.ConsumeAsync("workspace.company.create", [new RateLimitDimension("user", user.UserId.ToString())], 5, TimeSpan.FromHours(1), ct);
        if (!admission.IsAllowed)
        {
            Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString();
            return StatusCode(429, new { message = "Company creation is temporarily limited. Retry later." });
        }

        var result = await repository.CreateAsync(user.UserId, request.Name, ct);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid session", forbiddenMessage: "Company creation denied", notFoundMessage: "Not found", serverErrorMessage: "Company creation failed");
    }
}
