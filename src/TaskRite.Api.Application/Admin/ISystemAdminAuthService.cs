using TaskRite.Api.Application.Admin.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Admin;

public interface ISystemAdminAuthService
{
    Task<OperationResult<SystemAdminAuthResponse>> LoginAsync(SystemAdminLoginRequest request, string ip, CancellationToken cancellationToken = default);
    Task<OperationResult<SystemAdminAuthResponse>> RefreshAsync(SystemAdminRefreshRequest request, string ip, CancellationToken cancellationToken = default);
    Task<OperationResult<bool>> LogoutAsync(SystemAdminRefreshRequest request, CancellationToken cancellationToken = default);
}
