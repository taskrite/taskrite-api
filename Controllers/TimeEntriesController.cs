using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.TimeEntries.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/timeentries")]
[Authorize]
public sealed class TimeEntriesController : ControllerBase
{
    private readonly ITimeEntryService _timeEntryService;

    public TimeEntriesController(ITimeEntryService timeEntryService)
    {
        _timeEntryService = timeEntryService;
    }

    [HttpGet]
    public async Task<IActionResult> GetTimeEntries(
        [FromQuery] int productId,
        [FromQuery] string startDate,
        [FromQuery] string endDate,
        [FromQuery] int? taskId = null,
        [FromQuery] int? userId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _timeEntryService.GetTimeEntriesAsync(productId, startDate, endDate, taskId, userId, cancellationToken);
        return Respond(result);
    }

    [HttpPost]
    public async Task<IActionResult> CreateTimeEntry([FromBody] CreateTimeEntryDto dto, CancellationToken cancellationToken)
    {
        var result = await _timeEntryService.CreateTimeEntryAsync(dto, cancellationToken);
        return Respond(result);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateTimeEntry(int id, [FromBody] UpdateTimeEntryDto dto, CancellationToken cancellationToken)
    {
        var result = await _timeEntryService.UpdateTimeEntryAsync(id, dto, cancellationToken);
        return Respond(result);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteTimeEntry(int id, CancellationToken cancellationToken)
    {
        var result = await _timeEntryService.DeleteTimeEntryAsync(id, cancellationToken);
        return Respond(result);
    }

    private IActionResult Respond<T>(OperationResult<T> result)
        => this.ToActionResult(result, forbiddenMessage: "Forbidden", notFoundMessage: "Time entry not found", serverErrorMessage: "Internal server error");
}
