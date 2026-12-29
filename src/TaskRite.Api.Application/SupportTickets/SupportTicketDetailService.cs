using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketDetailService : ISupportTicketDetailService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketDetailRepository _repository;
    private readonly IWorkItemAccessService _workItems;

    public SupportTicketDetailService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketDetailRepository repository,
        IWorkItemAccessService workItems)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _workItems = workItems;
    }

    public async Task<OperationResult<SupportTicketDetailResult>> GetDetailAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<SupportTicketDetailResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketDetailResult>.Forbidden("You don't have access to this product");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketDetailResult>.Forbidden();

        var ticket = await _repository.GetTicketAsync(productId, ticketId, cancellationToken);
        if (ticket == null)
            return OperationResult<SupportTicketDetailResult>.NotFound("Ticket not found");

        var responses = await _repository.GetResponsesAsync(productId, ticketId, cancellationToken);
        var attachments = await _repository.GetAttachmentsAsync(ticketId, cancellationToken);
        var linkedTasks = await GetReadableLinkedTasksAsync(productId, ticketId, cancellationToken);
        var policies = await _repository.GetSlaPoliciesAsync(productId, cancellationToken);

        ticket.sla = TicketSlaCalculator.Calculate(ticket.createdAt, ticket.completedAt,
            ticket.status, ticket.priority, ticket.FirstOperationalResponseAt, policies);

        return OperationResult<SupportTicketDetailResult>.Success(new SupportTicketDetailResult
        {
            Ticket = ticket,
            Responses = responses.Where(response => !SupportTicketWritePolicy.HasLegacyMarker(response.content)).ToList(),
            Attachments = attachments,
            LinkedTasks = linkedTasks
        });
    }

    // Reading a ticket does not imply reading the tasks linked to it.
    private async Task<IReadOnlyCollection<LinkedTaskDto>> GetReadableLinkedTasksAsync(int productId, int ticketId, CancellationToken cancellationToken)
    {
        var linkedTasks = await _repository.GetLinkedTasksAsync(productId, ticketId, cancellationToken);
        if (linkedTasks.Count == 0)
            return [];

        var readableIds = await _workItems.GetReadableTaskIdsAsync(productId, _currentUser.UserId, linkedTasks.Select(task => task.Id), cancellationToken);
        return linkedTasks.Where(task => readableIds.Contains(task.Id)).ToList();
    }
}
