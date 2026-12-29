using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.GitLabIntegrations;

public sealed class GitLabPipelineService : IGitLabPipelineService
{
    private readonly IGitLabPermissionService _gitLabPermissionService;
    private readonly IGitLabPipelineClient _pipelines;

    public GitLabPipelineService(IGitLabPermissionService gitLabPermissionService, IGitLabPipelineClient pipelines)
    {
        _gitLabPermissionService = gitLabPermissionService;
        _pipelines = pipelines;
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabPipelineDto>>> GetPipelinesAsync(int productId, int? configId = null, string? status = null, string? reference = null, int page = 1, int pageSize = 50, CancellationToken cancellationToken = default)
    {
        var items = new List<GitLabPipelineDto>();
        if (configId.HasValue)
        {
            var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineView, cancellationToken);
            if (!access.Succeeded)
                return access.ToFailure<IReadOnlyCollection<GitLabPipelineDto>>();
            items.AddRange(await _pipelines.GetPipelinesAsync(productId, configId.Value, status, reference, page, pageSize));
        }
        else
        {
            var allowed = await _gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId, GitLabPermissionKeys.PipelineView, cancellationToken);
            if (!allowed.Succeeded)
                return allowed.ToFailure<IReadOnlyCollection<GitLabPipelineDto>>();
            foreach (var allowedConfigId in allowed.Value ?? Array.Empty<int>())
                items.AddRange(await _pipelines.GetPipelinesAsync(productId, allowedConfigId, status, reference, page, pageSize));
        }
        return OperationResult<IReadOnlyCollection<GitLabPipelineDto>>.Success(items);
    }

    public async Task<OperationResult<GitLabPipelineDetailDto>> GetPipelineDetailAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPipelineDetailDto>();

        var item = await _pipelines.GetPipelineDetailAsync(productId, configId, pipelineId);
        return item == null
            ? OperationResult<GitLabPipelineDetailDto>.NotFound("Pipeline not found")
            : OperationResult<GitLabPipelineDetailDto>.Success(item);
    }

    public async Task<OperationResult<IReadOnlyCollection<GitLabPipelineJobDto>>> GetPipelineJobsAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<GitLabPipelineJobDto>>();

        var items = await _pipelines.GetPipelineJobsAsync(productId, configId, pipelineId);
        return OperationResult<IReadOnlyCollection<GitLabPipelineJobDto>>.Success(items);
    }

    public async Task<OperationResult<GitLabJobTraceDto>> GetJobTraceAsync(int productId, int configId, long jobId, int maxBytes = 200000, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineLogsView, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabJobTraceDto>();

        var item = await _pipelines.GetJobTraceAsync(productId, configId, jobId, maxBytes);
        return item == null
            ? OperationResult<GitLabJobTraceDto>.NotFound("Job log not found")
            : OperationResult<GitLabJobTraceDto>.Success(item);
    }

    public async Task<OperationResult<GitLabPipelineJobDto>> RetryJobAsync(int productId, int configId, long jobId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineRetry, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPipelineJobDto>();

        var item = await _pipelines.RetryJobAsync(productId, configId, jobId);
        return item == null
            ? OperationResult<GitLabPipelineJobDto>.Validation("Could not retry the job")
            : OperationResult<GitLabPipelineJobDto>.Success(item);
    }

    public async Task<OperationResult<GitLabPipelineDto>> CancelPipelineAsync(int productId, int configId, long pipelineId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelineCancel, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPipelineDto>();

        var item = await _pipelines.CancelPipelineAsync(productId, configId, pipelineId);
        return item == null
            ? OperationResult<GitLabPipelineDto>.Validation("Could not cancel the pipeline")
            : OperationResult<GitLabPipelineDto>.Success(item);
    }

    public async Task<OperationResult<GitLabPipelineJobDto>> PlayJobAsync(int productId, int configId, long jobId, CancellationToken cancellationToken = default)
    {
        var access = await _gitLabPermissionService.AuthorizeAsync(productId, configId, GitLabPermissionKeys.PipelinePlay, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<GitLabPipelineJobDto>();

        var item = await _pipelines.PlayJobAsync(productId, configId, jobId);
        return item == null
            ? OperationResult<GitLabPipelineJobDto>.Validation("Could not start the manual job")
            : OperationResult<GitLabPipelineJobDto>.Success(item);
    }
}
