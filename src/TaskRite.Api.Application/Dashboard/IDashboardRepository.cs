using TaskRite.Api.Application.Dashboard.Models;

namespace TaskRite.Api.Application.Dashboard;

public interface IDashboardRepository
{
    Task<DashboardAccessSnapshot> GetAccessSnapshotAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<DashboardStatsDto> GetScopedStatsAsync(int productId, int userId, DashboardQuery query, DashboardAccessSnapshot access, CancellationToken cancellationToken = default);
    Task<DashboardLayoutDto?> GetUserLayoutAsync(int productId, int userId, string categoryCode, CancellationToken cancellationToken = default);
    Task SaveUserLayoutAsync(int productId, int userId, string categoryCode, DashboardLayoutDto layout, CancellationToken cancellationToken = default);
}
