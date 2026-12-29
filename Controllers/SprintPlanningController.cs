using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Controllers;

[ApiController, Authorize, Route("api/tasks")]
public sealed class SprintPlanningController(ITaskSprintCommandService commands, TaskSprintAnalyticsService analytics) : ControllerBase
{
    [HttpPatch("sprints/{sprintId:int}/schedule")]
    public async Task<IActionResult> Schedule(int sprintId, UpdateSprintScheduleRequest request)
        => this.ToActionResult(await commands.UpdateScheduleAsync(sprintId, request, User.GetUserId()));

    [HttpGet("products/{productId:int}/sprint-history")]
    public async Task<IActionResult> History(int productId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        => this.ToActionResult(await analytics.GetHistoryAsync(productId, User.GetUserId(), page, pageSize, HttpContext.RequestAborted));

    [HttpGet("sprints/{sprintId:int}/analytics")]
    public async Task<IActionResult> Analytics(int sprintId)
        => this.ToActionResult(await analytics.GetAnalyticsAsync(sprintId, User.GetUserId(), HttpContext.RequestAborted));
}
