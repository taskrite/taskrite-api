using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.Departments;

/// <summary>The access checks shared by the department services.</summary>
public sealed class DepartmentAccessGuard
{
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly IDepartmentRepository _repository;

    public DepartmentAccessGuard(ICurrentUserService currentUser, IProductAccessService productAccess, IDepartmentRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult> ValidateProductAccessOrManagerAsync(int productId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return NotAuthenticated();
        var hasAccess = await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken);
        var isManager = await _repository.IsProductManagerAsync(productId, _currentUser.UserId, cancellationToken);
        return hasAccess || isManager ? OperationResult.Success() : OperationResult.Forbidden("You do not have access to this product");
    }

    public async Task<OperationResult> ValidateProductManagerAsync(int productId, string forbiddenMessage, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return NotAuthenticated();
        return await _repository.IsProductManagerAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden(forbiddenMessage);
    }

    private static OperationResult NotAuthenticated() => OperationResult.Forbidden("Invalid token");
}
