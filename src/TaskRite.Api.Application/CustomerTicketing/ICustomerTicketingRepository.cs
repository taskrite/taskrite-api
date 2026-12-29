using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>Tickets of a product as the operations team sees them, internal notes included.</summary>
public interface ICustomerTicketingRepository
{
    Task<CustomerTicketReportDto> GetReportAsync(int productId, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> AddOperationsMessageAsync(int productId, int ticketId, int userId, string userName, CreateTicketMessageRequest request, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> UpdateTicketAsync(int productId, int ticketId, int userId, UpdateCustomerTicketRequest request, CancellationToken cancellationToken = default);

    Task<CustomerDeskSummaryDto> GetDeskSummaryAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<CustomerDeskTicketPageDto> ListDeskTicketsAsync(int productId, int userId, CustomerDeskTicketQuery query, CancellationToken cancellationToken = default);
    Task<CustomerDeskTicketDetailDto?> GetDeskTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    Task<int?> FindDeskTicketIdByCodeAsync(int productId, string code, CancellationToken cancellationToken = default);
    Task<bool> AssignTicketAsync(int productId, int ticketId, int? assignedUserId, int userId, CancellationToken cancellationToken = default);
    Task<bool> AddInternalMessageAsync(int productId, int ticketId, int userId, string senderName, string senderType, string messageBody, CancellationToken cancellationToken = default, IReadOnlyCollection<string>? attachmentKeys = null);
    Task<bool> AddPublicSystemMessageAsync(int productId, int ticketId, string messageBody, CancellationToken cancellationToken = default);
    Task<bool> MarkTicketReadAsync(int productId, int ticketId, CancellationToken cancellationToken = default);

    Task<CustomerTicketSettingsDto> GetSettingsAsync(int productId, CancellationToken cancellationToken = default);
    Task<bool> SaveTicketPrefixAsync(int productId, int userId, string prefix, CancellationToken cancellationToken = default);
}
