using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Dashboard.Models;

namespace TaskRite.Api.Application.Dashboard;

public interface IDashboardService
{
    Task<OperationResult<DashboardStatsDto>> GetStatsAsync(int productId, CancellationToken cancellationToken = default, DashboardQuery? query = null);
    Task<OperationResult<DashboardContextDto>> GetContextAsync(int productId, CancellationToken cancellationToken = default, int? departmentId = null);
    Task<OperationResult<DashboardLayoutDto>> SaveLayoutAsync(int productId, SaveDashboardLayoutRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<DashboardLayoutDto>> ResetLayoutAsync(int productId, string? departmentCategoryCode = null, CancellationToken cancellationToken = default, int? departmentId = null);
}

