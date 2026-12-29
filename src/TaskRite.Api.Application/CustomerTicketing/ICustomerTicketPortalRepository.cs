using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// Portal reads and writes. Every method that takes an access key hash resolves the active customer from it and
/// only touches that customer's tickets; internal notes and files are never returned.
/// </summary>
public interface ICustomerTicketPortalRepository
{
    /// <summary>The active customer for an access key, without tickets or messages.</summary>
    Task<CustomerTicketCustomerDto?> GetPortalCustomerAsync(string accessKeyHash, CancellationToken cancellationToken = default);
    Task<CustomerTicketsResponseDto?> GetPortalSessionAsync(string accessKeyHash, CancellationToken cancellationToken = default);
    /// <summary>One owned ticket with its complete public conversation (loaded when the customer opens it).</summary>
    Task<CustomerTicketDetailDto?> GetPortalTicketAsync(string accessKeyHash, int ticketId, CancellationToken cancellationToken = default);
    Task<int?> FindPortalTicketIdByCodeAsync(string accessKeyHash, string code, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> CreatePortalTicketAsync(string accessKeyHash, CreatePortalTicketRequest request, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> AddPortalMessageAsync(string accessKeyHash, int ticketId, CreateTicketMessageRequest request, CancellationToken cancellationToken = default);
    Task<CustomerTicketDetailDto?> SetPortalTicketStatusAsync(string accessKeyHash, int ticketId, string status, string systemMessage, CancellationToken cancellationToken = default);
    /// <summary>The operations user to notify about customer activity; null when nobody owns the ticket.</summary>
    Task<int?> GetTicketAssigneeAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
}
