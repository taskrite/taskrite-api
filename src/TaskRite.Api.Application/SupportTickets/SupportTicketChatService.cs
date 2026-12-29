using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketChatService : ISupportTicketChatService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketChatRepository _repository;

    public SupportTicketChatService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketChatRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult<IReadOnlyCollection<SupportTicketChatItem>>> SearchAccessibleTicketsAsync(int productId, string? search, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<IReadOnlyCollection<SupportTicketChatItem>>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<IReadOnlyCollection<SupportTicketChatItem>>.Forbidden();

        var departments = await _repository.GetUserDepartmentsAsync(productId, _currentUser.UserId, cancellationToken);
        if (departments.Count == 0)
            return OperationResult<IReadOnlyCollection<SupportTicketChatItem>>.Success(Array.Empty<SupportTicketChatItem>());

        var tickets = await _repository.SearchAccessibleTicketsAsync(productId, _currentUser.UserId, departments, search, cancellationToken);
        return OperationResult<IReadOnlyCollection<SupportTicketChatItem>>.Success(tickets);
    }

    public async Task<OperationResult<SupportTicketChatItem>> SendTicketMessageAsync(SendSupportTicketMessageRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<SupportTicketChatItem>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(request.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketChatItem>.Forbidden();
        if (!await _repository.CanAccessChatGroupAsync(request.ProductId, request.GroupId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketChatItem>.Forbidden();
        if (!await _repository.CanAccessTicketAsync(request.ProductId, request.TicketId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketChatItem>.Forbidden();

        var ticket = await _repository.GetTicketAsync(request.ProductId, request.TicketId, cancellationToken);
        if (ticket == null)
            return OperationResult<SupportTicketChatItem>.NotFound("Support ticket not found");

        await _repository.AddSupportTicketMessageAsync(request.GroupId, _currentUser.UserId, ticket, cancellationToken);
        return OperationResult<SupportTicketChatItem>.Success(ticket);
    }
}

