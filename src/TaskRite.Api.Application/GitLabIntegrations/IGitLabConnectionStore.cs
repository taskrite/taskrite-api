namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>The stored GitLab connections of a product. Only <see cref="GetProductConfigWithTokenAsync"/> returns a token.</summary>
public interface IGitLabConnectionStore
{
    Task<List<ProductGitIntegrationDto>> GetProductConfigsAsync(int productId);
    Task<ProductGitIntegrationRecord?> GetProductConfigWithTokenAsync(int productId, int? configId = null);

    /// <summary>Updates the connections that carry an id and adds the others. A stored connection that is not in the list stays as it is.</summary>
    Task SaveProductConfigsAsync(int productId, List<ProductGitIntegrationItemRequest> configs);

    Task DeleteProductConfigAsync(int productId, int configId);
}
