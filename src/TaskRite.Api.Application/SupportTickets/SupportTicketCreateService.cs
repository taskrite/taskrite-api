using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketCreateService : ISupportTicketCreateService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketCreateRepository _repository;
    private readonly IEmailDeliveryService _emailService;
    private readonly ILogger<SupportTicketCreateService> _logger;
    private readonly ISupportTicketRealtimeNotifier? _realtimeNotifier;

    public SupportTicketCreateService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketCreateRepository repository,
        IEmailDeliveryService emailService,
        ILogger<SupportTicketCreateService> logger,
        ISupportTicketRealtimeNotifier? realtimeNotifier = null)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _emailService = emailService;
        _logger = logger;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<OperationResult<CreateSupportTicketResult>> CreateAsync(int productId, CreateSupportTicketRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<CreateSupportTicketResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<CreateSupportTicketResult>.Forbidden("You don't have access to this product");
        if (string.IsNullOrWhiteSpace(request.Title) || request.ToDepartment <= 0)
            return OperationResult<CreateSupportTicketResult>.Validation("Title and Target Department are required");

        var actor = await _repository.GetActorContextAsync(productId, _currentUser.UserId, cancellationToken);
        if (!actor.DepartmentId.HasValue)
            return OperationResult<CreateSupportTicketResult>.Validation("User department not found. Please contact administrator.");
        if (actor.DepartmentId.Value == request.ToDepartment)
            return OperationResult<CreateSupportTicketResult>.Validation("Cannot create a ticket for your own department");
        if (!await _repository.IsDepartmentInProductAsync(productId, request.ToDepartment, cancellationToken))
            return OperationResult<CreateSupportTicketResult>.Validation("The target department does not belong to this product.");

        request.Title = request.Title.Trim();
        request.Description = request.Description ?? "";
        request.Priority = string.IsNullOrWhiteSpace(request.Priority) ? "medium" : SupportTicketWritePolicy.Priority(request.Priority);
        if (request.Priority == null)
            return OperationResult<CreateSupportTicketResult>.Validation("Unsupported ticket priority");
        if (request.IdempotencyKey != null && !SupportTicketWritePolicy.IsValidIdempotencyKey(request.IdempotencyKey))
            return OperationResult<CreateSupportTicketResult>.Validation("Invalid Idempotency-Key");

        SupportTicketCreateWrite write;
        try
        {
            write = request.IdempotencyKey == null
                ? new SupportTicketCreateWrite(await _repository.CreateAsync(productId, _currentUser.UserId, request, actor.DepartmentId.Value, actor, cancellationToken))
                : await _repository.CreateWithReceiptAsync(productId, _currentUser.UserId, request, actor.DepartmentId.Value, actor, cancellationToken);
        }
        catch (SupportTicketReceiptUnavailableException)
        {
            return OperationResult<CreateSupportTicketResult>.ServiceUnavailable("Ticket creation receipt schema is unavailable");
        }
        catch (SupportTicketConcurrencyException)
        {
            return OperationResult<CreateSupportTicketResult>.Conflict("Ticket creation is in progress; retry with the same key", "support_create_in_progress");
        }
        if (write.Conflict)
            return OperationResult<CreateSupportTicketResult>.Conflict("Idempotency-Key has already been used", "support_create_key_conflict");
        var ticketId = write.TicketId;

        var result = new CreateSupportTicketResult
        {
            TicketId = ticketId,
            Title = request.Title,
            Description = request.Description,
            Priority = request.Priority,
            FromDepartmentId = actor.DepartmentId.Value,
            ToDepartmentId = request.ToDepartment,
            Actor = actor
        };

        if (write.Replayed)
            return OperationResult<CreateSupportTicketResult>.Success(result);

        // A committed ticket remains successful even if a best-effort post-commit integration fails.
        // Replay never runs these integrations a second time; durable delivery is a separate contract.
        await PostCommitAsync(ticketId, "email", () => SendDepartmentTicketCreatedEmailAsync(productId, ticketId, request, actor, CancellationToken.None));
        await PostCommitAsync(ticketId, "realtime", () => NotifyTicketChangedAsync(productId, ticketId, "created", CancellationToken.None));

        return OperationResult<CreateSupportTicketResult>.Success(result);
    }

    private async Task PostCommitAsync(int ticketId, string integration, Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Committed ticket integration failed. TicketId={TicketId} Integration={Integration} FailureType={FailureType}", ticketId, integration, ex.GetType().Name);
        }
    }

    private async Task SendDepartmentTicketCreatedEmailAsync(int productId, int ticketId, CreateSupportTicketRequest request, TicketActorContext actor, CancellationToken cancellationToken)
    {
        var department = await _repository.GetDepartmentNotificationTargetAsync(productId, request.ToDepartment, cancellationToken);
        if (string.IsNullOrWhiteSpace(department?.Email))
            return;

        var email = SupportTicketCreatedEmail.Compose(ticketId, request, actor.DepartmentName, department.DepartmentName, actor.ActorName);
        await _emailService.SendEmailAsync(department.Email, email.Subject, email.Body, isHtml: true, cancellationToken);
    }

    private Task NotifyTicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken)
    {
        return _realtimeNotifier?.TicketChangedAsync(productId, ticketId, action, cancellationToken) ?? Task.CompletedTask;
    }
}





