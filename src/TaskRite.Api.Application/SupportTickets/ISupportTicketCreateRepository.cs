using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public interface ISupportTicketCreateRepository
{
    Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> IsDepartmentInProductAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<DepartmentNotificationTarget?> GetDepartmentNotificationTargetAsync(int productId, int departmentId, CancellationToken cancellationToken = default);
    Task<SupportTicketCreateWrite> CreateWithReceiptAsync(int productId, int userId, CreateSupportTicketRequest request, int fromDepartmentId, TicketActorContext actor, CancellationToken cancellationToken = default);
    Task<int> CreateAsync(int productId, int userId, CreateSupportTicketRequest request, int fromDepartmentId, TicketActorContext actor, CancellationToken cancellationToken = default);
}


