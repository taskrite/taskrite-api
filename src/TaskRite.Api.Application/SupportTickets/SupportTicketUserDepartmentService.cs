using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketUserDepartmentService : ISupportTicketUserDepartmentService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketUserDepartmentRepository _repository;

    public SupportTicketUserDepartmentService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketUserDepartmentRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult<SupportTicketUserDepartmentResult>> GetUserDepartmentAsync(int productId, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<SupportTicketUserDepartmentResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketUserDepartmentResult>.Forbidden("You don't have access to this product");

        var department = await _repository.GetUserDepartmentAsync(productId, _currentUser.UserId, cancellationToken);
        return OperationResult<SupportTicketUserDepartmentResult>.Success(department);
    }
}

