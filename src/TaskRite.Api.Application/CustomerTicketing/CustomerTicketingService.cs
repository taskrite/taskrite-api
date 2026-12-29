using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Application.Messaging.Dispatching;

namespace TaskRite.Api.Application.CustomerTicketing;

public sealed class CustomerTicketingService : ICustomerTicketingService
{
    private const string WaitingOnCustomer = "waiting-on-customer";

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly CustomerTicketOperationsAccess _access;
    private readonly ICustomerTicketingRepository _repository;
    private readonly CustomerTicketEmailNotifier _emails;
    private readonly INotificationDispatcher? _notificationDispatcher;
    private readonly ICustomerTicketAttachmentRepository? _attachments;

    public CustomerTicketingService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        CustomerTicketOperationsAccess access,
        ICustomerTicketingRepository repository,
        CustomerTicketEmailNotifier emails,
        INotificationDispatcher? notificationDispatcher = null,
        ICustomerTicketAttachmentRepository? attachments = null)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _access = access;
        _repository = repository;
        _emails = emails;
        _notificationDispatcher = notificationDispatcher;
        _attachments = attachments;
    }

    public async Task<OperationResult<CustomerTicketReportDto>> GetReportAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketReportDto>();

        var report = await _repository.GetReportAsync(productId, cancellationToken);
        return OperationResult<CustomerTicketReportDto>.Success(report);
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> SendOperationsMessageAsync(int productId, int ticketId, string userName, CreateTicketMessageRequest request, CancellationToken cancellationToken = default)
    {
        var attachmentKeys = CustomerTicketAttachmentRules.NormalizeKeys(request.AttachmentKeys);
        request.MessageBody ??= "";
        var problem = CustomerTicketRules.FindMessageProblem(request.MessageBody, attachmentKeys.Count);
        if (problem != null)
            return OperationResult<CustomerTicketDetailDto>.Validation(problem);
        if (!CustomerTicketRules.TryNormalizeOptionalStatus(request.Status, out var status))
            return OperationResult<CustomerTicketDetailDto>.Validation("Status is invalid.");
        request.Status = status ?? WaitingOnCustomer;

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var previousTicket = await _repository.GetTicketAsync(productId, ticketId, cancellationToken);
        if (attachmentKeys.Count > 0)
        {
            if (previousTicket == null)
                return OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.");
            var attachmentProblem = await FindAttachmentProblemAsync(productId, previousTicket, attachmentKeys, cancellationToken);
            if (attachmentProblem != null)
                return OperationResult<CustomerTicketDetailDto>.Validation(attachmentProblem);
        }
        request.AttachmentKeys = attachmentKeys.ToList();

        var ticket = await _repository.AddOperationsMessageAsync(productId, ticketId, _currentUser.UserId, userName, request, cancellationToken);
        if (ticket == null)
            return OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.");

        await _emails.AnnounceOperationsReplyAsync(productId, ticket, ResponderName(ticket, userName),
            ReplyEmailText(request.MessageBody, attachmentKeys.Count));

        // A reply without a chosen status moves the ticket to "waiting on customer" and the reply e-mail states the
        // current status, so only meaningful transitions (e.g. reply-and-resolve) get their own event.
        if (!string.Equals(ticket.Status, WaitingOnCustomer, StringComparison.OrdinalIgnoreCase))
            await AnnounceStatusChangeAsync(productId, ticket, previousTicket?.Status, cancellationToken);

        return OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    public async Task<OperationResult<CustomerTicketDetailDto>> UpdateTicketAsync(int productId, int ticketId, UpdateCustomerTicketRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
            return OperationResult<CustomerTicketDetailDto>.Validation("Request body is required.");
        if (!CustomerTicketRules.TryNormalizeOptionalStatus(request.Status, out var status))
            return OperationResult<CustomerTicketDetailDto>.Validation("Status is invalid.");
        if (!CustomerTicketRules.TryNormalizeOptionalPriority(request.Priority, out var priority))
            return OperationResult<CustomerTicketDetailDto>.Validation("Priority is invalid.");
        if (status == null && priority == null)
            return OperationResult<CustomerTicketDetailDto>.Validation("Status or Priority is required.");
        request.Status = status;
        request.Priority = priority;

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketDetailDto>();

        var previousTicket = await _repository.GetTicketAsync(productId, ticketId, cancellationToken);
        var ticket = await _repository.UpdateTicketAsync(productId, ticketId, _currentUser.UserId, request, cancellationToken);
        if (ticket == null)
            return OperationResult<CustomerTicketDetailDto>.NotFound("Ticket not found.");

        await AnnounceStatusChangeAsync(productId, ticket, previousTicket?.Status, cancellationToken);

        if (previousTicket != null && priority != null
            && !string.Equals(previousTicket.Priority, ticket.Priority, StringComparison.OrdinalIgnoreCase))
        {
            await AddInternalEventAsync(productId, ticketId,
                $"event:priority:{previousTicket.Priority}:{ticket.Priority}:{_currentUser.UserId}", cancellationToken);
        }

        return OperationResult<CustomerTicketDetailDto>.Success(ticket);
    }

    public async Task<OperationResult<CustomerDeskSummaryDto>> GetDeskSummaryAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskSummaryDto>();

        var summary = await _repository.GetDeskSummaryAsync(productId, _currentUser.UserId, cancellationToken);
        return OperationResult<CustomerDeskSummaryDto>.Success(summary);
    }

    public async Task<OperationResult<CustomerDeskTicketPageDto>> ListDeskTicketsAsync(int productId, CustomerDeskTicketQuery query, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketPageDto>();

        query ??= new CustomerDeskTicketQuery();
        var view = (query.View ?? "open").Trim().ToLowerInvariant();
        if (!CustomerTicketRules.Views.Contains(view))
            return OperationResult<CustomerDeskTicketPageDto>.Validation("View is invalid.");
        if (!CustomerTicketRules.TryNormalizeOptionalStatus(query.Status, out _))
            return OperationResult<CustomerDeskTicketPageDto>.Validation("Status is invalid.");
        if (!CustomerTicketRules.TryNormalizeOptionalPriority(query.Priority, out _))
            return OperationResult<CustomerDeskTicketPageDto>.Validation("Priority is invalid.");
        if (!string.IsNullOrWhiteSpace(query.Sort) && !CustomerTicketRules.Sorts.Contains(query.Sort.Trim().ToLowerInvariant()))
            return OperationResult<CustomerDeskTicketPageDto>.Validation("Sort is invalid.");
        query.View = view;

        var page = await _repository.ListDeskTicketsAsync(productId, _currentUser.UserId, query, cancellationToken);
        return OperationResult<CustomerDeskTicketPageDto>.Success(page);
    }

    public async Task<OperationResult<CustomerDeskTicketDetailDto>> GetDeskTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketDetailDto>();

        var ticket = await _repository.GetDeskTicketAsync(productId, ticketId, cancellationToken);
        return ticket == null
            ? OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.")
            : OperationResult<CustomerDeskTicketDetailDto>.Success(ticket);
    }

    public async Task<OperationResult<CustomerDeskTicketDetailDto>> GetDeskTicketByKeyAsync(int productId, string ticketKey, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketDetailDto>();

        var key = ticketKey?.Trim() ?? "";
        var code = CustomerTicketReference.TryExtractCode(key);
        int? ticketId = code == null ? null : await _repository.FindDeskTicketIdByCodeAsync(productId, code, cancellationToken);

        // Links created before reference codes existed carried the numeric id; keep them working.
        ticketId ??= CustomerTicketReference.TryParseLegacyId(key);

        return ticketId == null
            ? OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.")
            : await GetDeskTicketAsync(productId, ticketId.Value, cancellationToken);
    }

    public async Task<OperationResult<CustomerDeskTicketDetailDto>> AssignTicketAsync(int productId, int ticketId, AssignCustomerTicketRequest request, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketDetailDto>();

        var assignee = request?.AssignedUserId is > 0 ? request.AssignedUserId : null;
        if (assignee.HasValue && !await _productAccess.HasAccessAsync(productId, assignee.Value, cancellationToken))
            return OperationResult<CustomerDeskTicketDetailDto>.Validation("Assignee must be a member of this product.");

        var existing = await _repository.GetDeskTicketAsync(productId, ticketId, cancellationToken);
        if (existing == null)
            return OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.");
        if (existing.AssignedUserId == assignee)
            return OperationResult<CustomerDeskTicketDetailDto>.Success(existing);

        if (!await _repository.AssignTicketAsync(productId, ticketId, assignee, _currentUser.UserId, cancellationToken))
            return OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.");

        var assignmentEvent = assignee.HasValue
            ? $"event:assigned:{assignee.Value}:{_currentUser.UserId}"
            : $"event:unassigned:{_currentUser.UserId}";
        await AddInternalEventAsync(productId, ticketId, assignmentEvent, cancellationToken);

        if (assignee.HasValue && assignee.Value != _currentUser.UserId)
            await NotifyAssigneeAsync(productId, existing, assignee.Value, cancellationToken);

        return await GetDeskTicketAsync(productId, ticketId, cancellationToken);
    }

    public async Task<OperationResult<CustomerDeskTicketDetailDto>> AddInternalNoteAsync(int productId, int ticketId, string userName, CreateInternalNoteRequest request, CancellationToken cancellationToken = default)
    {
        var body = request?.MessageBody?.Trim() ?? "";
        var attachmentKeys = CustomerTicketAttachmentRules.NormalizeKeys(request?.AttachmentKeys);
        var problem = CustomerTicketRules.FindMessageProblem(body, attachmentKeys.Count);
        if (problem != null)
            return OperationResult<CustomerDeskTicketDetailDto>.Validation(problem);

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketDetailDto>();

        if (attachmentKeys.Count > 0)
        {
            var ticket = await _repository.GetTicketAsync(productId, ticketId, cancellationToken);
            if (ticket == null)
                return OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.");
            var attachmentProblem = await FindAttachmentProblemAsync(productId, ticket, attachmentKeys, cancellationToken);
            if (attachmentProblem != null)
                return OperationResult<CustomerDeskTicketDetailDto>.Validation(attachmentProblem);
        }

        var senderName = string.IsNullOrWhiteSpace(userName) ? "Operations" : userName.Trim();
        var added = await _repository.AddInternalMessageAsync(productId, ticketId, _currentUser.UserId, senderName,
            CustomerTicketSenderTypes.Operations, body, cancellationToken, attachmentKeys);
        return added
            ? await GetDeskTicketAsync(productId, ticketId, cancellationToken)
            : OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.");
    }

    public async Task<OperationResult<CustomerDeskTicketDetailDto>> MarkTicketReadAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerDeskTicketDetailDto>();

        return await _repository.MarkTicketReadAsync(productId, ticketId, cancellationToken)
            ? await GetDeskTicketAsync(productId, ticketId, cancellationToken)
            : OperationResult<CustomerDeskTicketDetailDto>.NotFound("Ticket not found.");
    }

    public async Task<OperationResult<CustomerTicketSettingsDto>> GetSettingsAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketSettingsDto>();

        return OperationResult<CustomerTicketSettingsDto>.Success(await _repository.GetSettingsAsync(productId, cancellationToken));
    }

    public async Task<OperationResult<CustomerTicketSettingsDto>> UpdateSettingsAsync(int productId, UpdateCustomerTicketSettingsRequest request, CancellationToken cancellationToken = default)
    {
        var prefix = CustomerTicketReference.NormalizePrefix(request?.TicketPrefix);
        if (prefix == null)
        {
            return OperationResult<CustomerTicketSettingsDto>.Validation(
                $"TicketPrefix must be {CustomerTicketReference.PrefixMinLength}-{CustomerTicketReference.PrefixMaxLength} characters using A-Z and 0-9.");
        }

        var access = await _access.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketSettingsDto>();

        if (!await _repository.SaveTicketPrefixAsync(productId, _currentUser.UserId, prefix, cancellationToken))
            return OperationResult<CustomerTicketSettingsDto>.Validation("Customer ticket settings are not available until database migration 0059 is applied.");

        return OperationResult<CustomerTicketSettingsDto>.Success(await _repository.GetSettingsAsync(productId, cancellationToken));
    }

    private Task<string?> FindAttachmentProblemAsync(int productId, CustomerTicketDetailDto ticket, IReadOnlyCollection<string> attachmentKeys, CancellationToken cancellationToken)
        => PendingAttachmentCheck.FindProblemAsync(_attachments, attachmentKeys,
            new AttachmentLinkScope(productId, ticket.CustomerId, ticket.Id, CustomerTicketSenderTypes.Operations, _currentUser.UserId), cancellationToken);

    /// <summary>Records a status change in the public conversation and e-mails the customer. Does nothing when the status is the same.</summary>
    private async Task AnnounceStatusChangeAsync(int productId, CustomerTicketDetailDto ticket, string? oldStatus, CancellationToken cancellationToken)
    {
        if (!HasStatusChanged(oldStatus, ticket.Status))
            return;

        await _repository.AddPublicSystemMessageAsync(productId, ticket.Id, StatusEvent(oldStatus, ticket.Status), cancellationToken);
        await _emails.AnnounceStatusChangeAsync(productId, ticket, oldStatus);
    }

    private Task AddInternalEventAsync(int productId, int ticketId, string eventBody, CancellationToken cancellationToken)
        => _repository.AddInternalMessageAsync(productId, ticketId, _currentUser.UserId,
            CustomerTicketSenderTypes.System, CustomerTicketSenderTypes.System, eventBody, cancellationToken);

    private async Task NotifyAssigneeAsync(int productId, CustomerDeskTicketDetailDto ticket, int assignee, CancellationToken cancellationToken)
    {
        if (_notificationDispatcher == null)
            return;

        await CustomerTicketNotifications.TryNotifyAsync(_notificationDispatcher, productId, new[] { assignee },
            "Customer ticket assigned to you",
            $"{CustomerTicketReference.WithSubject(ticket.Reference, ticket.Subject)} - {ticket.Customer?.CompanyName}",
            ticket.Id, cancellationToken, ticket.Reference);
    }

    /// <summary>The name stored with the reply (the author's profile name), else the login name.</summary>
    private static string ResponderName(CustomerTicketDetailDto ticket, string userName)
    {
        var storedName = ticket.Messages.LastOrDefault(message => message.SenderType == CustomerTicketSenderTypes.Operations)?.SenderName;
        return string.IsNullOrEmpty(storedName) ? userName : storedName;
    }

    private static string ReplyEmailText(string messageBody, int attachmentCount)
    {
        if (string.IsNullOrWhiteSpace(messageBody))
            return $"New files were added to your ticket ({attachmentCount}). You can download them from the support portal.";
        return attachmentCount > 0
            ? $"{messageBody}\n\n(Attached files in the portal: {attachmentCount})"
            : messageBody;
    }

    private static string StatusEvent(string? oldStatus, string newStatus)
        => $"event:status:{(string.IsNullOrWhiteSpace(oldStatus) ? "-" : oldStatus.Trim())}:{newStatus.Trim()}";

    private static bool HasStatusChanged(string? oldStatus, string? newStatus)
    {
        if (string.IsNullOrWhiteSpace(newStatus))
            return false;
        if (string.IsNullOrWhiteSpace(oldStatus))
            return true;
        return !string.Equals(oldStatus.Trim(), newStatus.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
