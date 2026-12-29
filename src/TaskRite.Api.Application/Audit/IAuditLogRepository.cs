using TaskRite.Api.Application.Audit.Models;

namespace TaskRite.Api.Application.Audit;

public interface IAuditLogRepository
{
    Task<AuditUserSnapshot> GetUserSnapshotAsync(int userId, CancellationToken cancellationToken = default);
    Task<bool> CanViewProductAuditAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> CanViewDepartmentAuditAsync(int productId, int departmentId, int userId, CancellationToken cancellationToken = default);
    Task InsertAsync(AuditLogRecord record, CancellationToken cancellationToken = default);
    Task<PagedAuditLogResultDto> GetProductAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default);
    Task<PagedAuditLogResultDto> GetDepartmentAuditLogsAsync(ProductAuditLogQuery query, CancellationToken cancellationToken = default);
    Task<ProductAuditLogDetailDto?> GetAuditLogDetailAsync(int productId, long auditLogId, CancellationToken cancellationToken = default);
    Task<ProductAuditLogDetailDto?> GetDepartmentAuditLogDetailAsync(int productId, int departmentId, long auditLogId, CancellationToken cancellationToken = default);
}

