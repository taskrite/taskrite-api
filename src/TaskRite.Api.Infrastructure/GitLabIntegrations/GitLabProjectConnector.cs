using System.Net.Http.Headers;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

/// <summary>
/// Opens a GitLab project with the token of a stored connection. GitLab accepts the token in two headers:
/// most requests send both, the ones for creating and comparing branches only PRIVATE-TOKEN.
/// </summary>
public sealed class GitLabProjectConnector(IHttpClientFactory httpClientFactory, IGitLabConnectionStore connections)
{
    private const string PrivateTokenHeader = "PRIVATE-TOKEN";

    /// <summary>Null when the product has no such connection, or it is switched off or has no token.</summary>
    public async Task<GitLabProject?> OpenAsync(int productId, int? configId)
        => await FindUsableConfigAsync(productId, configId) is { } config ? Open(config) : null;

    /// <inheritdoc cref="OpenAsync"/>
    public async Task<GitLabProject?> OpenWithPrivateTokenAsync(int productId, int? configId)
        => await FindUsableConfigAsync(productId, configId) is { } config ? OpenWithPrivateToken(config) : null;

    public GitLabProject Open(ProductGitIntegrationRecord config)
    {
        var httpClient = CreateClient(config);
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.PersonalAccessToken);
        return new GitLabProject(httpClient, config);
    }

    public GitLabProject OpenWithPrivateToken(ProductGitIntegrationRecord config) => new(CreateClient(config), config);

    public static bool IsUsable(ProductGitIntegrationRecord config) => config.IsActive && !string.IsNullOrWhiteSpace(config.PersonalAccessToken);

    private async Task<ProductGitIntegrationRecord?> FindUsableConfigAsync(int productId, int? configId)
    {
        var config = await connections.GetProductConfigWithTokenAsync(productId, configId);
        return config != null && IsUsable(config) ? config : null;
    }

    private HttpClient CreateClient(ProductGitIntegrationRecord config)
    {
        // The named client carries the egress policy; see GitLabHttpMessageHandlerFactory.
        var httpClient = httpClientFactory.CreateClient("GitLab");
        httpClient.DefaultRequestHeaders.Remove(PrivateTokenHeader);
        httpClient.DefaultRequestHeaders.Add(PrivateTokenHeader, config.PersonalAccessToken);
        return httpClient;
    }
}
