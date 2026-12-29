namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>Pipelines and jobs in GitLab. Null means GitLab refused, or the connection cannot be used.</summary>
public interface IGitLabPipelineClient
{
    Task<List<GitLabPipelineDto>> GetPipelinesAsync(int productId, int configId, string? status = null, string? reference = null, int page = 1, int pageSize = 50);
    Task<GitLabPipelineDetailDto?> GetPipelineDetailAsync(int productId, int configId, long pipelineId);
    Task<List<GitLabPipelineJobDto>> GetPipelineJobsAsync(int productId, int configId, long pipelineId);
    Task<GitLabJobTraceDto?> GetJobTraceAsync(int productId, int configId, long jobId, int maxBytes = 200000);
    Task<GitLabPipelineJobDto?> RetryJobAsync(int productId, int configId, long jobId);
    Task<GitLabPipelineJobDto?> PlayJobAsync(int productId, int configId, long jobId);
    Task<GitLabPipelineDto?> CancelPipelineAsync(int productId, int configId, long pipelineId);
}
