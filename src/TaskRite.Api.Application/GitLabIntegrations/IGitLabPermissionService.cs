using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

public interface IGitLabPermissionService
{
    IReadOnlyCollection<GitLabPermissionDefinitionDto> GetCatalog();
    Task<OperationResult<GitLabEffectiveConfigSummaryDto>> GetEffectiveConfigsAsync(int productId, CancellationToken cancellationToken = default)
        => Task.FromResult(OperationResult<GitLabEffectiveConfigSummaryDto>.ServiceUnavailable("Effective config discovery is unsupported."));
    Task<OperationResult<GitLabPermissionSetDto>> GetPermissionSetAsync(int productId, int userId, int? configId = null, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabPermissionSetDto>> UpdatePermissionSetAsync(UpdateGitLabPermissionsRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<GitLabEffectivePermissionDto>>> GetCurrentUserEffectivePermissionsAsync(int productId, int? configId = null, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<int>>> GetAuthorizedConfigIdsAsync(int productId, string permission, CancellationToken cancellationToken = default);
    Task<OperationResult> AuthorizeAsync(int productId, int? configId, string permission, CancellationToken cancellationToken = default);
}
