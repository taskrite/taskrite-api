namespace TaskRite.Api.Application.GitLabIntegrations;

public interface IGitLabPermissionRepository
{
    Task<bool> IsProductMemberAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> IsProductGitLabAdministratorAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<bool> ConfigBelongsToProductAsync(int productId, int configId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<int>> GetProductConfigIdsAsync(int productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetProductPermissionStatesAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetRepositoryPermissionStatesAsync(int productId, int userId, int configId, CancellationToken cancellationToken = default);
    Task SavePermissionStatesAsync(int productId, int userId, int? configId, IReadOnlyDictionary<string, string> states, int actorUserId, CancellationToken cancellationToken = default);
}
