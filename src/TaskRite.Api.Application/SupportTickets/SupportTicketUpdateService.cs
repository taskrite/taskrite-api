using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketUpdateService : ISupportTicketUpdateService
{
    private const string AssigneeUnavailableCode = "support_assignee_unavailable";

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketUpdateRepository _repository;
    private readonly ISupportTicketRealtimeNotifier? _realtimeNotifier;
    private readonly ISupportTicketFollowerNotifier? _followers;

    public SupportTicketUpdateService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketUpdateRepository repository,
        ISupportTicketRealtimeNotifier? realtimeNotifier = null,
        ISupportTicketFollowerNotifier? followers = null)
    {
        _followers = followers;
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult<SupportTicketUpdateResult>> UpdateAsync(int productId, int ticketId, UpdateSupportTicketRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<SupportTicketUpdateResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketUpdateResult>.Forbidden("You don't have access to this product");
        var normalizationError = NormalizeFields(request);
        if (normalizationError != null)
            return OperationResult<SupportTicketUpdateResult>.Validation(normalizationError);

        var canAccessTicket = await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken);

        var state = await _repository.GetStateAsync(productId, ticketId, cancellationToken);
        if (state == null)
            return OperationResult<SupportTicketUpdateResult>.NotFound("Ticket not found");

        if (!request.AssignedToSpecified)
            request.AssignedTo = state.OldAssigned;

        var changes = SupportTicketUpdateChanges.Between(request, state);
        // Full-object clients may echo unchanged protected fields. Assignment alone never permits changes to them.
        if (!canAccessTicket && (changes.Status || changes.Priority))
            return OperationResult<SupportTicketUpdateResult>.Forbidden();

        var canAssignTicket = changes.Assignment && await _repository.CanAssignTicketAsync(productId, _currentUser.UserId, cancellationToken);
        if (!canAccessTicket && !canAssignTicket)
            return OperationResult<SupportTicketUpdateResult>.Forbidden();
        if (changes.Assignment && !canAssignTicket)
            return OperationResult<SupportTicketUpdateResult>.Forbidden();

        if (changes.Assignment && request.AssignedTo.HasValue)
        {
            var assigneeError = await ValidateAssigneeAsync(productId, request.AssignedTo.Value, state.ToDepartmentId, cancellationToken);
            if (assigneeError != null)
                return assigneeError;
        }

        var actor = await _repository.GetActorContextAsync(productId, _currentUser.UserId, cancellationToken);
        SupportTicketUpdateResult? result;
        try
        {
            result = await _repository.UpdateAsync(productId, ticketId, _currentUser.UserId, request, state, actor, cancellationToken);
        }
        catch (SupportTicketConcurrencyException)
        {
            return OperationResult<SupportTicketUpdateResult>.Conflict("Ticket changed; reload before retrying", "support_ticket_changed");
        }

        if (result == null)
            return OperationResult<SupportTicketUpdateResult>.NotFound("Ticket not found");

        if (!result.StatusChanged && !result.PriorityChanged && !result.AssignmentChanged)
            return OperationResult<SupportTicketUpdateResult>.Success(result);

        await NotifyTicketChangedAsync(productId, ticketId, "updated", cancellationToken);
        if (result.StatusChanged)
            await NotifyFollowersAsync(productId, ticketId, result);

        return OperationResult<SupportTicketUpdateResult>.Success(result);
    }

    /// <summary>Replaces status and priority by their canonical spelling. Returns the error text when one is unknown.</summary>
    private static string? NormalizeFields(UpdateSupportTicketRequest request)
    {
        if (request.Status != null)
        {
            var status = SupportTicketWritePolicy.Status(request.Status);
            if (status == null)
                return "Unsupported ticket status";
            request.Status = status;
        }

        if (request.Priority != null)
        {
            var priority = SupportTicketWritePolicy.Priority(request.Priority);
            if (priority == null)
                return "Unsupported ticket priority";
            request.Priority = priority;
        }

        return null;
    }

    /// <summary>An assignee must belong to the product and to the ticket's target department. Null when valid.</summary>
    private async Task<OperationResult<SupportTicketUpdateResult>?> ValidateAssigneeAsync(int productId, int assigneeId, int? targetDepartmentId, CancellationToken cancellationToken)
    {
        if (!await _repository.IsUserInProductAsync(productId, assigneeId, cancellationToken))
            return OperationResult<SupportTicketUpdateResult>.Validation("The assignee does not belong to this product.", default, AssigneeUnavailableCode);
        if (!targetDepartmentId.HasValue)
            return OperationResult<SupportTicketUpdateResult>.Validation("The target department of the ticket was not found.");
        if (!await _repository.IsUserInDepartmentForProductAsync(productId, assigneeId, targetDepartmentId.Value, cancellationToken))
            return OperationResult<SupportTicketUpdateResult>.Validation("The assignee is not in the target department of the ticket.", default, AssigneeUnavailableCode);
        return null;
    }

    private async Task NotifyFollowersAsync(int productId, int ticketId, SupportTicketUpdateResult result)
    {
        if (_followers == null)
            return;

        try
        {
            await _followers.NotifyAsync(productId, ticketId, _currentUser.UserId, "The status of a ticket you follow changed",
                $"SUP-{ticketId}: {StatusLabel(result.OldStatus)} → {StatusLabel(result.NewStatus)}", CancellationToken.None);
        }
        catch { /* the update has committed; follower notification is best effort */ }
    }

    public static string StatusLabel(string? status) => (status ?? "").ToLowerInvariant() switch
    {
        "open" => "Open",
        "in-progress" => "In progress",
        "reopened" => "Reopened",
        "resolved" => "Resolved",
        "completed" => "Completed",
        "closed" => "Closed",
        _ => status ?? "-"
    };

    private Task NotifyTicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken)
    {
        return _realtimeNotifier?.TicketChangedAsync(productId, ticketId, action, cancellationToken) ?? Task.CompletedTask;
    }
}
