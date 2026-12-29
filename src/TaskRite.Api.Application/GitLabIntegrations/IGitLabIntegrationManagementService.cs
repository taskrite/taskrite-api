using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>The GitLab connections of a product: read, save and remove.</summary>
public interface IGitLabIntegrationManagementService
{
    Task<OperationResult<IReadOnlyCollection<ProductGitIntegrationDto>>> GetConfigAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabIntegrationSuccessResponseDto>> SaveConfigAsync(int productId, UpsertProductGitIntegrationRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabIntegrationSuccessResponseDto>> DeleteConfigAsync(int productId, int configId, CancellationToken cancellationToken = default);
}
