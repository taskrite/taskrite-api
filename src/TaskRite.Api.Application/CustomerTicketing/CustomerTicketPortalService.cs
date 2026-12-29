using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Application.CustomerTicketing;

public sealed class CustomerTicketPortalService : ICustomerTicketPortalService
{
    /// <summary>A new ticket can only take files uploaded without a ticket; id 0 never matches an existing one.</summary>
    private const int NoTicketYet = 0;

    private readonly ICustomerTicketPortalRepository _repository;
    private readonly CustomerPortalAccess _access;
    private readonly INotificationDispatcher? _notificationDispatcher;
    private readonly ICustomerTicketAttachmentRepository? _attachments;

    public CustomerTicketPortalService(
        ICustomerTicketPortalRepository repository,
        CustomerPortalAccess access,
        INotificationDispatcher? notificationDispatcher = null,
        ICustomerTicketAttachmentRepository? attachments = null)
    {
        _repository = repository;
        _access = access;
        _notificationDispatcher = notificationDispatcher;
        _attachments = attachments;
    }

    public async Task<OperationResult<CustomerTicketsResponseDto>> GetPortalSessionAsync(string accessKey, CancellationToken cancellationToken = default)
    {
        var session = await _repository.GetPortalSessionAsync(CustomerPortalAccessKey.Hash(accessKey), cancellationToken);
        if (session == null)
            return OperationResult<CustomerTicketsResponseDto>.NotFound("Access key is invalid.");

        var access = await _access.EnsurePlanAllowsAsync(session.customer, cancellationToken);
        return access.Succeeded
            ? OperationResult<CustomerTicketsResponseDto>.Success(session)
            : access.ToFailure<CustomerTicketsResponseDto>();
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> GetTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default)
    {
        var access = await _access.AuthorizeAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var ticket = await _repository.GetPortalTicketAsync(CustomerPortalAccessKey.Hash(accessKey), ticketId, cancellationToken);
        return ticket == null
            ? OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.")
            : OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> CreateTicketAsync(string accessKey, CreatePortalTicketRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Description))
            return OperationResult<CustomerTicketDetailDto>.Validation("Subject and Description are required.");
        request.Subject = request.Subject.Trim();
        request.Description = request.Description.Trim();
        if (request.Subject.Length > CustomerTicketRules.SubjectMax)
            return OperationResult<CustomerTicketDetailDto>.Validation($"Subject must be at most {CustomerTicketRules.SubjectMax} characters.");
        if (request.Description.Length > CustomerTicketRules.BodyMax)
            return OperationResult<CustomerTicketDetailDto>.Validation($"Description must be at most {CustomerTicketRules.BodyMax} characters.");
        if (!CustomerTicketRules.TryNormalizeOptionalPriority(request.Priority, out var priority))
            return OperationResult<CustomerTicketDetailDto>.Validation("Priority is invalid.");
        request.Priority = priority ?? "medium";

        var access = await _access.AuthorizeAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var customer = access.Value!;
        var attachmentKeys = CustomerTicketAttachmentRules.NormalizeKeys(request.AttachmentKeys);
        var attachmentProblem = await FindAttachmentProblemAsync(customer, NoTicketYet, attachmentKeys, cancellationToken);
        if (attachmentProblem != null)
            return OperationResult<CustomerTicketDetailDto>.Validation(attachmentProblem);
        request.AttachmentKeys = attachmentKeys.ToList();

        var ticket = await _repository.CreatePortalTicketAsync(CustomerPortalAccessKey.Hash(accessKey), request, cancellationToken);
        if (ticket == null)
            return OperationResult<CustomerTicketDetailDto>.NotFound("Access key is invalid.");

        await NotifyOperationsAsync(customer, ticket, "New customer ticket", cancellationToken);
        return OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> SendMessageAsync(string accessKey, int ticketId, CreateTicketMessageRequest request, CancellationToken cancellationToken = default)
    {
        var attachmentKeys = CustomerTicketAttachmentRules.NormalizeKeys(request.AttachmentKeys);
        request.MessageBody ??= "";
        var problem = CustomerTicketRules.FindMessageProblem(request.MessageBody, attachmentKeys.Count);
        if (problem != null)
            return OperationResult<CustomerTicketDetailDto>.Validation(problem);
        // Customers never choose a status through the reply endpoint.
        request.Status = null;

        var access = await _access.AuthorizeAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var customer = access.Value!;
        var attachmentProblem = await FindAttachmentProblemAsync(customer, ticketId, attachmentKeys, cancellationToken);
        if (attachmentProblem != null)
            return OperationResult<CustomerTicketDetailDto>.Validation(attachmentProblem);
        request.AttachmentKeys = attachmentKeys.ToList();

        var ticket = await _repository.AddPortalMessageAsync(CustomerPortalAccessKey.Hash(accessKey), ticketId, request, cancellationToken);
        if (ticket == null)
            return OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.");

        await NotifyOperationsAsync(customer, ticket, "Customer replied", cancellationToken);
        return OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    public async Task<int?> ResolvePortalTicketIdAsync(string accessKey, string ticketKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(ticketKey))
            return null;
        var key = ticketKey.Trim();

        // Reference codes win: an all-digit code must never be mistaken for a database id.
        var code = CustomerTicketReference.TryExtractCode(key);
        if (code != null)
        {
            var ticketId = await _repository.FindPortalTicketIdByCodeAsync(CustomerPortalAccessKey.Hash(accessKey), code, cancellationToken);
            if (ticketId.HasValue)
                return ticketId;
        }

        // Legacy clients and databases without reference codes still address tickets by id;
        // every portal read and write checks the ownership of that id later.
        return CustomerTicketReference.TryParseLegacyId(key);
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> ResolveTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default)
    {
        var access = await _access.AuthorizeAsync(accessKey, cancellationToken);
        return access.Succeeded
            ? await SetStatusAsync(accessKey, ticketId, "resolved", "event:customer-resolved", cancellationToken)
            : access.ToFailure<CustomerTicketDetailDto>();
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> ReopenTicketAsync(string accessKey, int ticketId, CancellationToken cancellationToken = default)
    {
        var access = await _access.AuthorizeAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var result = await SetStatusAsync(accessKey, ticketId, "open", "event:customer-reopened", cancellationToken);
        if (result.Succeeded)
            await NotifyOperationsAsync(access.Value!, result.Value!, "Customer reopened the ticket", cancellationToken);
        return result;
    }

    private async Task<OperationResult<CustomerTicketDetailDto>> SetStatusAsync(string accessKey, int ticketId, string status, string eventBody, CancellationToken cancellationToken)
    {
        var ticket = await _repository.SetPortalTicketStatusAsync(CustomerPortalAccessKey.Hash(accessKey), ticketId, status, eventBody, cancellationToken);
        return ticket == null
            ? OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.")
            : OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    private Task<string?> FindAttachmentProblemAsync(CustomerTicketCustomerDto customer, int ticketId, IReadOnlyCollection<string> attachmentKeys, CancellationToken cancellationToken)
        => PendingAttachmentCheck.FindProblemAsync(_attachments, attachmentKeys,
            new AttachmentLinkScope(customer.ProductId, customer.Id, ticketId, CustomerTicketSenderTypes.Customer, UploadedByUserId: null), cancellationToken);

    private async Task NotifyOperationsAsync(CustomerTicketCustomerDto customer, CustomerTicketDetailDto ticket, string title, CancellationToken cancellationToken)
    {
        if (_notificationDispatcher == null)
            return;

        var assignee = await FindAssigneeAsync(customer.ProductId, ticket.Id, cancellationToken);
        await CustomerTicketNotifications.TryNotifyAsync(
            _notificationDispatcher,
            customer.ProductId,
            assignee is > 0 ? new[] { assignee.Value } : Array.Empty<int>(),
            title,
            $"{CustomerTicketReference.WithSubject(ticket.Reference, ticket.Subject)} - {customer.CompanyName}",
            ticket.Id,
            cancellationToken,
            ticket.Reference);
    }

    private async Task<int?> FindAssigneeAsync(int productId, int ticketId, CancellationToken cancellationToken)
    {
        try
        {
            return await _repository.GetTicketAssigneeAsync(productId, ticketId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Older databases without the desk columns still receive a product-wide notification.
            return null;
        }
    }
}
