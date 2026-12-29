using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Audit;

public interface IAuditLogService
{
    Task RecordAsync(AuditLogEntryRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<PagedAuditLogResultDto>> GetProductAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default);
    Task<OperationResult<PagedAuditLogResultDto>> GetDepartmentAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductAuditLogDetailDto>> GetAuditLogDetailAsync(int productId, long auditLogId, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductAuditLogDetailDto>> GetDepartmentAuditLogDetailAsync(int productId, int departmentId, long auditLogId, CancellationToken cancellationToken = default);
}

