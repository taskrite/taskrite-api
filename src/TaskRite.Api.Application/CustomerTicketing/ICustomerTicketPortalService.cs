using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>What a customer can do through their portal link.</summary>
public interface ICustomerTicketPortalService
{
    Task<OperationResult<CustomerTicketsResponseDto>> GetPortalSessionAsync(string accessKey, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> CreateTicketAsync(string accessKey, CreatePortalTicketRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> GetTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> SendMessageAsync(string accessKey, int ticketId, CreateTicketMessageRequest request, CancellationToken cancellationToken = default);
    /// <summary>Maps a portal route key (reference code or legacy numeric id) to the owned ticket id.</summary>
    Task<int?> ResolvePortalTicketIdAsync(string accessKey, string ticketKey, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> ResolveTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> ReopenTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default);
}
