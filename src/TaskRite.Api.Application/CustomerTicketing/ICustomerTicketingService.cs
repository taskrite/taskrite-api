using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>Ticket handling by the operations team.</summary>
public interface ICustomerTicketingService
{
    Task<OperationResult<CustomerTicketReportDto>> GetReportAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> SendOperationsMessageAsync(int productId, int ticketId, string userName, CreateTicketMessageRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketDetailDto>> UpdateTicketAsync(int productId, int ticketId, UpdateCustomerTicketRequest request, CancellationToken cancellationToken = default);

    Task<OperationResult<CustomerDeskSummaryDto>> GetDeskSummaryAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerDeskTicketPageDto>> ListDeskTicketsAsync(int productId, CustomerDeskTicketQuery query, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerDeskTicketDetailDto>> GetDeskTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default);
    /// <summary>Opens a desk ticket by its reference ("CT-7KQ2-M9XD" or "7KQ2M9XD"); used for shareable links.</summary>
    Task<OperationResult<CustomerDeskTicketDetailDto>> GetDeskTicketByKeyAsync(int productId, string ticketKey, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerDeskTicketDetailDto>> AssignTicketAsync(int productId, int ticketId, AssignCustomerTicketRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerDeskTicketDetailDto>> AddInternalNoteAsync(int productId, int ticketId, string userName, CreateInternalNoteRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerDeskTicketDetailDto>> MarkTicketReadAsync(int productId, int ticketId, CancellationToken cancellationToken = default);

    Task<OperationResult<CustomerTicketSettingsDto>> GetSettingsAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketSettingsDto>> UpdateSettingsAsync(int productId, UpdateCustomerTicketSettingsRequest request, CancellationToken cancellationToken = default);
}
