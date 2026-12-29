using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/products/{productId:int}/audit-logs")]
public sealed class ProductAuditLogsController : ControllerBase
{
    private readonly IAuditLogService _auditLogService;

    public ProductAuditLogsController(IAuditLogService auditLogService)
    {
        _auditLogService = auditLogService;
    }

    [HttpGet]
    public async Task<IActionResult> Get(
        int productId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? search = null,
        [FromQuery] string? action = null,
        [FromQuery] string? entityType = null,
        [FromQuery] int? actorUserId = null,
        [FromQuery] int? targetUserId = null,
        [FromQuery] string? severity = null,
        [FromQuery] bool? isSuccess = null,
        [FromQuery] DateTime? dateFrom = null,
        [FromQuery] DateTime? dateTo = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _auditLogService.GetProductAuditLogsAsync(new ProductAuditLogQuery
        {
            ProductId = productId,
            Page = page,
            PageSize = pageSize,
            Search = search,
            Action = action,
            EntityType = entityType,
            ActorUserId = actorUserId,
            TargetUserId = targetUserId,
            Severity = severity,
            IsSuccess = isSuccess,
            DateFrom = dateFrom,
            DateTo = dateTo,
            SortDirection = sortDirection
        }, cancellationToken);

        return this.ToActionResult(result, unauthorizedMessage: "Invalid token", forbidWithoutBody: true, serverErrorMessage: "Server error");
    }

    [HttpGet("{auditLogId:long}")]
    public async Task<IActionResult> GetDetail(int productId, long auditLogId, CancellationToken cancellationToken)
    {
        var result = await _auditLogService.GetAuditLogDetailAsync(productId, auditLogId, cancellationToken);
        return this.ToActionResult(result, unauthorizedMessage: "Invalid token", forbidWithoutBody: true, serverErrorMessage: "Server error");
    }
}

