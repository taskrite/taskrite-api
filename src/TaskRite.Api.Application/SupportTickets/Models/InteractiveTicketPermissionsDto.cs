namespace TaskRite.Api.Application.SupportTickets.Models;

public sealed record InteractiveTicketPermissionsDto(int ContractVersion, int TicketId, int ProductId, int UserId,
    bool CanRead, bool CanReply, bool CanUpdate, bool CanAssign, bool CanDelete);
