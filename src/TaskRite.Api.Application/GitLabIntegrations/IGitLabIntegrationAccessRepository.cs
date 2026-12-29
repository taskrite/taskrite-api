namespace TaskRite.Api.Application.GitLabIntegrations;

public interface IGitLabIntegrationAccessRepository
{
    Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
}
