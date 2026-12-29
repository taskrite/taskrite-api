using System.Text;
using System.Text.Json;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabPipelineClient(GitLabProjectConnector projects) : IGitLabPipelineClient
{
    private const int MaxPageSize = 100;
    private const int MinTraceBytes = 1000;
    private const int MaxTraceBytes = 1000000;
    private static readonly TimeSpan TraceTimeout = TimeSpan.FromSeconds(30);

    public async Task<List<GitLabPipelineDto>> GetPipelinesAsync(int productId, int configId, string? status = null, string? reference = null, int page = 1, int pageSize = 50)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return [];

        using var json = await project.GetJsonAsync(PipelinesPath(status, reference, page, pageSize));
        if (json == null || json.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return json.RootElement.EnumerateArray()
            .Select(item => GitLabPipelineMapper.MapPipeline(project.Config, item))
            .OrderByDescending(item => item.UpdatedAt ?? item.CreatedAt ?? DateTime.MinValue)
            .ThenByDescending(item => item.Id)
            .ToList();
    }

    public async Task<GitLabPipelineDetailDto?> GetPipelineDetailAsync(int productId, int configId, long pipelineId)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        using var json = await project.GetJsonAsync($"/pipelines/{pipelineId}");
        if (json == null)
            return null;

        var detail = GitLabPipelineMapper.MapPipelineDetail(project.Config, json.RootElement);
        detail.Jobs = await GetPipelineJobsAsync(productId, configId, pipelineId);
        return detail;
    }

    public async Task<List<GitLabPipelineJobDto>> GetPipelineJobsAsync(int productId, int configId, long pipelineId)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return [];

        using var response = await project.GetAsync($"/pipelines/{pipelineId}/jobs?include_retried=true&per_page=100");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("GitLab pipeline jobs request failed.", null, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (json.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return json.RootElement.EnumerateArray()
            .Select(item => GitLabPipelineMapper.MapJob(project.Config, item))
            .OrderBy(item => item.Stage)
            .ThenBy(item => item.Name)
            .ToList();
    }

    public async Task<GitLabJobTraceDto?> GetJobTraceAsync(int productId, int configId, long jobId, int maxBytes = 200000)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        using var timeout = new CancellationTokenSource(TraceTimeout);
        using var response = await project.GetHeadersAsync($"/jobs/{jobId}/trace", timeout.Token);
        if (!response.IsSuccessStatusCode)
            return null;

        var limit = Math.Clamp(maxBytes, MinTraceBytes, MaxTraceBytes);
        // One byte more than the limit shows whether the log goes on.
        var buffer = new byte[limit + 1];
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        var readBytes = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token);
        var truncated = readBytes > limit;
        var shownBytes = truncated ? limit : readBytes;

        return new GitLabJobTraceDto
        {
            ConfigId = project.Config.Id,
            JobId = jobId,
            Trace = Encoding.UTF8.GetString(buffer, 0, shownBytes),
            Size = truncated ? response.Content.Headers.ContentLength ?? shownBytes : shownBytes,
            Truncated = truncated
        };
    }

    public Task<GitLabPipelineJobDto?> RetryJobAsync(int productId, int configId, long jobId)
        => RunJobActionAsync(productId, configId, jobId, "retry");

    public Task<GitLabPipelineJobDto?> PlayJobAsync(int productId, int configId, long jobId)
        => RunJobActionAsync(productId, configId, jobId, "play");

    public async Task<GitLabPipelineDto?> CancelPipelineAsync(int productId, int configId, long pipelineId)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        using var json = await project.PostJsonAsync($"/pipelines/{pipelineId}/cancel");
        return json == null ? null : GitLabPipelineMapper.MapPipeline(project.Config, json.RootElement);
    }

    private async Task<GitLabPipelineJobDto?> RunJobActionAsync(int productId, int configId, long jobId, string action)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return null;

        using var json = await project.PostJsonAsync($"/jobs/{jobId}/{action}");
        return json == null ? null : GitLabPipelineMapper.MapJob(project.Config, json.RootElement);
    }

    private static string PipelinesPath(string? status, string? reference, int page, int pageSize)
    {
        var path = $"/pipelines?page={Math.Max(1, page)}&per_page={Math.Clamp(pageSize, 1, MaxPageSize)}&order_by=updated_at&sort=desc";
        if (!string.IsNullOrWhiteSpace(status))
            path += $"&status={Uri.EscapeDataString(status.Trim())}";
        if (!string.IsNullOrWhiteSpace(reference))
            path += $"&ref={Uri.EscapeDataString(reference.Trim())}";
        return path;
    }
}
