using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Hubs;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/products")]
public class DepartmentsController : ControllerBase
{
    private readonly IDepartmentService _departmentService;
    private readonly IDepartmentMemberService _memberService;
    private readonly IAuditLogService _auditLogService;

    public DepartmentsController(IDepartmentService departmentService, IDepartmentMemberService memberService, IAuditLogService auditLogService)
    {
        _departmentService = departmentService;
        _memberService = memberService;
        _auditLogService = auditLogService;
    }

    [HttpGet("{productId:int}/department-categories")]
    public async Task<IActionResult> GetDepartmentCategories(int productId, CancellationToken cancellationToken = default)
    {
        var result = await _departmentService.GetCategoriesAsync(productId, cancellationToken);
        return result.Succeeded ? Ok(new { categories = result.Value }) : ToErrorResult(result, "Could not load department categories");
    }

    [HttpPost("{productId:int}/department-categories")]
    public async Task<IActionResult> CreateDepartmentCategory(int productId, [FromBody] CreateDepartmentCategoryDto dto, CancellationToken cancellationToken = default)
    {
        var result = await _departmentService.CreateCategoryAsync(productId, new DepartmentCategoryRequest
        {
            Name = dto?.Name,
            Code = dto?.Code,
            Description = dto?.Description,
            DashboardTemplateKey = dto?.DashboardTemplateKey
        }, cancellationToken);
        return result.Succeeded ? Ok(new { category = result.Value }) : ToErrorResult(result, "Could not create the department category");
    }

    [HttpGet("{productId:int}/departments")]
    public async Task<IActionResult> GetDepartments(
        int productId,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _departmentService.ListAsync(productId, page, pageSize, search, status, cancellationToken);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not load departments");

            return Ok(new DepartmentsDataResponseDto<List<DepartmentDto>>
            {
                departments = result.Value!.Items.ToList(),
                total = result.Value.Total,
                page = result.Value.Page,
                pageSize = result.Value.PageSize
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not load departments" });
        }
    }

    [HttpGet("{productId:int}/departments/{departmentId:int}")]
    public async Task<IActionResult> GetDepartmentDetail(int productId, int departmentId)
    {
        try
        {
            var result = await _departmentService.GetDetailAsync(productId, departmentId);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not load department details");

            return Ok(result.Value);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not load department details" });
        }
    }

    [HttpPost("{productId:int}/departments")]
    public async Task<IActionResult> CreateDepartment(int productId, [FromBody] CreateUpdateDepartmentDto dto)
    {
        try
        {
            var result = await _departmentService.CreateAsync(productId, ToDepartmentRequest(dto));
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not create the department");

            return Ok(new DepartmentCreatedResponseDto
            {
                message = "Department created",
                department = new DepartmentCreatedDto
                {
                    id = result.Value!.Id,
                    productId = result.Value.ProductId,
                    name = result.Value.Name,
                    description = result.Value.Description,
                    email = result.Value.Email,
                    categoryId = result.Value.CategoryId,
                    categoryCode = result.Value.CategoryCode,
                    categoryName = result.Value.CategoryName,
                    userCount = result.Value.UserCount
                }
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not create the department" });
        }
    }

    [HttpPut("{productId:int}/departments/{departmentId:int}")]
    public async Task<IActionResult> UpdateDepartment(int productId, int departmentId, [FromBody] CreateUpdateDepartmentDto dto)
    {
        try
        {
            var result = await _departmentService.UpdateAsync(productId, departmentId, ToDepartmentRequest(dto));
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not update the department");
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId);

            return Ok(new SuccessResponseDto
            {
                Message = "Department updated",
                Success = true
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not update the department" });
        }
    }

    [HttpDelete("{productId:int}/departments/{departmentId:int}")]
    public async Task<IActionResult> DeleteDepartment(int productId, int departmentId)
    {
        try
        {
            var result = await _departmentService.DeleteAsync(productId, departmentId);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not delete the department");
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId);

            return Ok(new SuccessResponseDto
            {
                Message = "Department deleted",
                Success = true
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not delete the department" });
        }
    }

    [HttpGet("{productId:int}/departments/{departmentId:int}/users")]
    public async Task<IActionResult> GetDepartmentUsers(int productId, int departmentId)
    {
        try
        {
            var result = await _memberService.GetUsersAsync(productId, departmentId);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not load members");

            return Ok(new UserDataResponseDto<List<DepartmentUserDto>>
            {
                users = result.Value!.ToList()
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not load members" });
        }
    }

    [HttpPost("{productId:int}/departments/{departmentId:int}/users")]
    public async Task<IActionResult> AddUserToDepartment(int productId, int departmentId, [FromBody] AddUserToDepartmentDto dto)
    {
        try
        {
            var result = await _memberService.AddUserAsync(productId, departmentId, new AddUserToDepartmentRequest
            {
                UserId = dto?.userId ?? 0,
                Role = dto?.role,
                IsPrimary = dto?.isPrimary ?? false
            });
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not add the user");
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId);

            return Ok(new SuccessResponseDto
            {
                Message = result.Message ?? "User added",
                Success = true
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not add the user" });
        }
    }

    [HttpPut("{productId:int}/departments/{departmentId:int}/users/{userId:int}/primary")]
    public async Task<IActionResult> SetPrimaryDepartment(int productId, int departmentId, int userId, CancellationToken cancellationToken = default)
    {
        var result = await _memberService.SetPrimaryDepartmentAsync(productId, departmentId, userId, cancellationToken);
        if (result.Succeeded)
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId, userId);
        return result.Succeeded
            ? Ok(new SuccessResponseDto { Message = "Primary department updated", Success = true })
            : ToErrorResult(result, "Could not update the primary department");
    }

    [HttpPut("{productId:int}/departments/{departmentId:int}/users/{userId:int}/role")]
    public async Task<IActionResult> SetDepartmentMemberRole(int productId, int departmentId, int userId, [FromBody] SetDepartmentMemberRoleDto dto, CancellationToken cancellationToken = default)
    {
        var result = await _memberService.SetMemberRoleAsync(productId, departmentId, userId, dto?.role, cancellationToken);
        if (result.Succeeded)
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId, userId);
        return result.Succeeded
            ? Ok(new SuccessResponseDto { Message = "Department role updated", Success = true })
            : ToErrorResult(result, "Could not update the department role");
    }

    [HttpDelete("{productId:int}/departments/{departmentId:int}/users/{userId:int}")]
    public async Task<IActionResult> RemoveUserFromDepartment(int productId, int departmentId, int userId)
    {
        try
        {
            var result = await _memberService.RemoveUserAsync(productId, departmentId, userId);
            if (!result.Succeeded)
                return ToErrorResult(result, "Could not remove the user");
            await DashboardAccessNotifications.PublishAsync(HttpContext, productId);

            return Ok(new SuccessResponseDto
            {
                Message = "User removed",
                Success = true
            });
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Could not remove the user" });
        }
    }

    [HttpGet("{productId:int}/departments/{departmentId:int}/audit-logs")]
    public async Task<IActionResult> GetDepartmentAuditLogs(
        int productId,
        int departmentId,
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
        var result = await _auditLogService.GetDepartmentAuditLogsAsync(new ProductAuditLogQuery
        {
            ProductId = productId,
            DepartmentId = departmentId,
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

        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result, "Could not load audit records");
    }

    [HttpGet("{productId:int}/departments/{departmentId:int}/audit-logs/{auditLogId:long}")]
    public async Task<IActionResult> GetDepartmentAuditLogDetail(int productId, int departmentId, long auditLogId, CancellationToken cancellationToken)
    {
        var result = await _auditLogService.GetDepartmentAuditLogDetailAsync(productId, departmentId, auditLogId, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result, "Could not load the audit record");
    }

    /// <summary>A missing body becomes an empty request, so the service answers with its own validation message.</summary>
    private static DepartmentRequest ToDepartmentRequest(CreateUpdateDepartmentDto? dto) => new()
    {
        Name = dto?.Name,
        Description = dto?.Description,
        Email = dto?.Email,
        CategoryId = dto?.CategoryId,
        SortOrder = dto?.SortOrder ?? 100
    };

    private IActionResult ToErrorResult(OperationResult result, string fallbackMessage) => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult<T>(OperationResult<T> result, string fallbackMessage) => ToErrorResult(result.ErrorType, result.Message, fallbackMessage);

    private IActionResult ToErrorResult(OperationErrorType errorType, string? resultMessage, string fallbackMessage)
    {
        var body = new ApiErrorMessageDto { message = resultMessage ?? fallbackMessage };
        return errorType switch
        {
            OperationErrorType.Validation => BadRequest(body),
            OperationErrorType.NotFound => NotFound(body),
            OperationErrorType.Forbidden or OperationErrorType.Unauthorized => StatusCode(403, body),
            _ => StatusCode(500, new ErrorResponseDto { Message = fallbackMessage })
        };
    }
}
