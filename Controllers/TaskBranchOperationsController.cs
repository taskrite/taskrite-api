using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, Route("api/tasks/branch-operations")]
[TypeFilter(typeof(TaskConcurrencyCapabilityFilter))]
public sealed class TaskBranchOperationsController(ITaskBranchRecovery recovery) : ControllerBase
{
    [HttpGet("product/{productId:int}")]
    public async Task<IActionResult> List(int productId, [FromQuery] int limit = 20, CancellationToken ct = default)
        => this.ToActionResult(await recovery.ListAsync(productId, ActorId, limit, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Status(Guid id, CancellationToken ct)
        => this.ToActionResult(await recovery.StatusAsync(id, ActorId, ct));

    [HttpPost("{id:guid}/reconcile")]
    public async Task<IActionResult> Reconcile(Guid id, CancellationToken ct)
        => this.ToActionResult(await recovery.ReconcileAsync(id, ActorId, ct));

    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decision(Guid id, [FromBody] BranchRecoveryDecision decision, CancellationToken ct)
        => this.ToActionResult(await recovery.DecideAsync(id, ActorId, decision, ct));

    [HttpPost("batch/{productId:int}")]
    public async Task<IActionResult> Batch(int productId, [FromQuery] int limit = 4, CancellationToken ct = default)
        => this.ToActionResult(await recovery.RunBatchAsync(productId, ActorId, limit, ct));

    // Unlike User.GetUserId(), this does not fall back to the "nameid" and "sub" claims: the recovery service compares
    // the caller with the same single claim.
    private int ActorId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : 0;
}
