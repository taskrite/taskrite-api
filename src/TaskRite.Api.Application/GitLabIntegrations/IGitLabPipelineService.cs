using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>GitLab pipelines and jobs, each operation behind its GitLab permission.</summary>
public interface IGitLabPipelineService
{
    Task<OperationResult<IReadOnlyCollection<GitLabPipelineDto>>> GetPipelinesAsync(int productId, int? configId = null, string? status = null, string? reference = null, int page = 1, int pageSize = 50, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabPipelineDetailDto>> GetPipelineDetailAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<GitLabPipelineJobDto>>> GetPipelineJobsAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabJobTraceDto>> GetJobTraceAsync(int productId, int configId, long jobId, int maxBytes = 200000, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabPipelineJobDto>> RetryJobAsync(int productId, int configId, long jobId, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabPipelineDto>> CancelPipelineAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default);
    Task<OperationResult<GitLabPipelineJobDto>> PlayJobAsync(int productId, int configId, long jobId, CancellationToken cancellationToken = default);
}
