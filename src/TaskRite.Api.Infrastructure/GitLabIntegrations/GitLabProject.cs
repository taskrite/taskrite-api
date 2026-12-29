using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

/// <summary>One GitLab project, reached with the token of its connection. Paths are relative to the project's API address.</summary>
public sealed class GitLabProject(HttpClient httpClient, ProductGitIntegrationRecord config)
{
    private readonly string _apiUrl = $"{config.BaseUrl.TrimEnd('/')}/api/v4";

    private string ProjectUrl => $"{_apiUrl}/projects/{Uri.EscapeDataString(config.ProjectId)}";

    internal ProductGitIntegrationRecord Config => config;

    public Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken = default)
        => httpClient.GetAsync(ProjectUrl + path, cancellationToken);

    /// <summary>
    /// Returns as soon as the headers arrive. The size limit and the timeout of the client do not cover the body:
    /// the caller reads only as much as it needs, with the same token.
    /// </summary>
    public Task<HttpResponseMessage> GetHeadersAsync(string path, CancellationToken cancellationToken)
        => httpClient.GetAsync(ProjectUrl + path, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    public async Task<HttpResponseMessage> PostAsync(string path, Dictionary<string, string>? form = null)
    {
        using var content = form == null ? null : new FormUrlEncodedContent(form);
        return await httpClient.PostAsync(ProjectUrl + path, content);
    }

    public async Task<HttpResponseMessage> PutAsync(string path, Dictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        return await httpClient.PutAsync(ProjectUrl + path, content);
    }

    /// <summary>The reply as JSON, or null when GitLab answered with an error status.</summary>
    public async Task<JsonDocument?> GetJsonAsync(string path) => await ReadJsonAsync(await GetAsync(path));

    /// <summary>The GitLab user that the token belongs to, or null when GitLab answered with an error status.</summary>
    public async Task<JsonDocument?> GetTokenOwnerJsonAsync() => await ReadJsonAsync(await httpClient.GetAsync($"{_apiUrl}/user"));

    /// <inheritdoc cref="GetJsonAsync"/>
    public async Task<JsonDocument?> PostJsonAsync(string path, Dictionary<string, string>? form = null) => await ReadJsonAsync(await PostAsync(path, form));

    /// <inheritdoc cref="GetJsonAsync"/>
    public async Task<JsonDocument?> PutJsonAsync(string path, Dictionary<string, string> form) => await ReadJsonAsync(await PutAsync(path, form));

    private static async Task<JsonDocument?> ReadJsonAsync(HttpResponseMessage response)
    {
        using (response)
            return response.IsSuccessStatusCode ? JsonDocument.Parse(await response.Content.ReadAsStringAsync()) : null;
    }
}
