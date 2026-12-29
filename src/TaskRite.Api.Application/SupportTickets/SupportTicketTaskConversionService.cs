using System.Text;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketTaskConversionService : ISupportTicketTaskConversionService
{
    private readonly ILogger<SupportTicketTaskConversionService>? _logger;
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketTaskConversionRepository _repository;
    private readonly ISupportTicketRealtimeNotifier? _realtimeNotifier;

    public SupportTicketTaskConversionService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketTaskConversionRepository repository,
        ISupportTicketRealtimeNotifier? realtimeNotifier = null,
        ILogger<SupportTicketTaskConversionService>? logger = null)
    {
        _logger = logger;
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult<TicketTaskConversionResult>> ConvertAsync(int productId, int ticketId, ConvertTicketToTaskDto request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<TicketTaskConversionResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<TicketTaskConversionResult>.Forbidden("You don't have access to this product");
        if (!await _repository.CanAccessTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult<TicketTaskConversionResult>.Forbidden();

        var ticket = await _repository.GetTicketAsync(productId, ticketId, cancellationToken);
        if (ticket == null)
            return OperationResult<TicketTaskConversionResult>.NotFound("Ticket not found");

        var productColumnId = await _repository.ResolveProductColumnAsync(productId, request.ProductColumnId, cancellationToken);
        if (request.ProductColumnId.HasValue && request.ProductColumnId > 0 && productColumnId == null)
        {
            return OperationResult<TicketTaskConversionResult>.Validation("Selected task column does not belong to this product");
        }

        request.ProductColumnId = productColumnId;
        await ApplyTicketDefaultsAsync(request, ticket, cancellationToken);

        TicketTaskConversionResult result;
        try
        {
            result = await _repository.ConvertAsync(productId, ticketId, _currentUser.UserId, request, ticket, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<TicketTaskConversionResult>.Forbidden();
        }
        catch (ArgumentException)
        {
            return OperationResult<TicketTaskConversionResult>.Validation("Invalid task conversion fields.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("FailureType={FailureType} Ticket conversion failed for ticket {TicketId}.", ex.GetType().Name, ticketId);
            return OperationResult<TicketTaskConversionResult>.Conflict("Task conversion could not be completed.");
        }

        // The repository has committed. Secondary delivery failures must not turn success into a retryable mutation error.
        try
        {
            await NotifyTicketChangedAsync(productId, ticketId, "converted-to-task", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("FailureType={FailureType} Conversion realtime failed for ticket {TicketId}.", ex.GetType().Name, ticketId);
        }

        return OperationResult<TicketTaskConversionResult>.Success(result);
    }

    /// <summary>Fills the task fields the caller left empty from the ticket.</summary>
    private async Task ApplyTicketDefaultsAsync(ConvertTicketToTaskDto request, SupportTicketForTaskConversion ticket, CancellationToken cancellationToken)
    {
        // A supplied principal determines identity in the repository transaction.
        if (!request.AssigneePrincipalId.HasValue)
            request.AssigneeId ??= ticket.Assigned_To ?? _currentUser.UserId;

        if (!string.IsNullOrWhiteSpace(request.Assignee))
            request.Assignee = request.Assignee.Trim();
        else if (request.AssigneeId.HasValue)
            request.Assignee = await _repository.GetDisplayNameAsync(request.AssigneeId.Value, cancellationToken);
        else
            request.Assignee = string.Empty;

        request.Title = string.IsNullOrWhiteSpace(request.Title)
            ? $"SUP-{ticket.Id} - {ticket.Title}"
            : request.Title.Trim();
        request.Description = string.IsNullOrWhiteSpace(request.Description)
            ? BuildTaskDescriptionFromTicket(ticket)
            : request.Description.Trim();
        request.Priority = string.IsNullOrWhiteSpace(request.Priority) ? ticket.Priority ?? "medium" : request.Priority.Trim();
    }

    private static string BuildTaskDescriptionFromTicket(SupportTicketForTaskConversion ticket)
    {
        var builder = new StringBuilder();
        builder.AppendLine(ticket.Description ?? "");
        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine($"Kaynak ticket: #{ticket.Id}");
        builder.AppendLine($"Ticket durumu: {ticket.Status}");
        builder.AppendLine($"Ticket onceligi: {ticket.Priority}");
        return builder.ToString().Trim();
    }

    private Task NotifyTicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken)
    {
        return _realtimeNotifier?.TicketChangedAsync(productId, ticketId, action, cancellationToken) ?? Task.CompletedTask;
    }
}
