using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Controllers;

[ApiController]
[Route("api/products/{productId}/gitlab")]
[Authorize]
public sealed class GitLabIntegrationsController : ControllerBase
{
    private readonly IGitLabIntegrationManagementService _connections;
    private readonly IGitLabMergeRequestService _mergeRequests;
    private readonly IGitLabPipelineService _pipelines;
    private readonly IGitLabPermissionService _permissions;
    private readonly ILogger<GitLabIntegrationsController> _logger;

    public GitLabIntegrationsController(
        IGitLabIntegrationManagementService connections,
        IGitLabMergeRequestService mergeRequests,
        IGitLabPipelineService pipelines,
        IGitLabPermissionService permissions,
        ILogger<GitLabIntegrationsController>? logger = null)
    {
        _connections = connections;
        _mergeRequests = mergeRequests;
        _pipelines = pipelines;
        _permissions = permissions;
        _logger = logger ?? NullLogger<GitLabIntegrationsController>.Instance;
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(int productId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _connections.GetConfigAsync(productId, cancellationToken);
            if (!result.Succeeded)
                return Respond(result);

            var configs = result.Value ?? Array.Empty<ProductGitIntegrationDto>();
            return configs.Count == 0 ? NoContent() : Ok(new { configs });
        }
        catch (Exception ex)
        {
            SafeFailureDiagnostics.Write(_logger, LogLevel.Error, new EventId(71002, "GitLabConfigReadFailed"), ex, "GitLabConfigRead", HttpContext?.TraceIdentifier);
            return Failure("Could not load the GitLab connection.");
        }
    }

    [HttpPut("config")]
    public async Task<IActionResult> SaveConfig(int productId, [FromBody] UpsertProductGitIntegrationRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _connections.SaveConfigAsync(productId, request, cancellationToken);
            return Respond(result);
        }
        catch (Exception ex)
        {
            SafeFailureDiagnostics.Write(_logger, LogLevel.Error, new EventId(71001, "GitLabConfigSaveFailed"), ex, "GitLabConfigSave", HttpContext?.TraceIdentifier);
            return Failure("Could not save the GitLab connection.");
        }
    }

    [HttpDelete("config/{configId:int}")]
    public async Task<IActionResult> DeleteConfig(int productId, int configId, CancellationToken cancellationToken)
    {
        var result = await _connections.DeleteConfigAsync(productId, configId, cancellationToken);
        return Respond(result);
    }

    [HttpGet("commit-diff")]
    public async Task<IActionResult> GetCommitDiff(int productId, [FromQuery] string sha, [FromQuery] string branchName, CancellationToken cancellationToken)
    {
        var result = await _mergeRequests.GetCommitDiffAsync(productId, sha, branchName, cancellationToken);
        return Respond(result, value => new { diff = value });
    }

    [HttpGet("merge-requests")]
    public async Task<IActionResult> GetMergeRequests(int productId, [FromQuery] string? state = "opened", CancellationToken cancellationToken = default)
    {
        return await RespondOrFailAsync(
            _mergeRequests.GetMergeRequestsAsync(productId, state ?? "opened", cancellationToken),
            "Could not load merge requests.", ItemsBody);
    }

    [HttpGet("branches/{configId:int}")]
    public async Task<IActionResult> GetBranches(int productId, int configId, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.GetBranchesAsync(productId, configId, cancellationToken),
            "Could not load branches.", ItemsBody);
    }

    [HttpGet("merge-requests/{configId:int}/{mergeRequestIid:int}")]
    public async Task<IActionResult> GetMergeRequestDetail(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.GetMergeRequestDetailAsync(productId, configId, mergeRequestIid, cancellationToken),
            "Could not load merge request details.");
    }

    [HttpPost("merge-requests")]
    public async Task<IActionResult> CreateMergeRequest(int productId, [FromBody] CreateGitLabMergeRequestRequest request, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.CreateMergeRequestAsync(productId, request, cancellationToken),
            "Could not create the merge request.");
    }

    [HttpPost("merge-requests/{configId:int}/{mergeRequestIid:int}/approve")]
    public async Task<IActionResult> ApproveMergeRequest(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.ApproveMergeRequestAsync(productId, configId, mergeRequestIid, cancellationToken),
            "Could not approve the merge request.");
    }

    [HttpPost("merge-requests/{configId:int}/{mergeRequestIid:int}/reject")]
    public async Task<IActionResult> RejectMergeRequest(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.RejectMergeRequestAsync(productId, configId, mergeRequestIid, cancellationToken),
            "Could not reject the merge request.");
    }

    [HttpPost("merge-requests/{configId:int}/{mergeRequestIid:int}/merge")]
    public async Task<IActionResult> MergeMergeRequest(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken)
    {
        return await RespondOrFailAsync(
            _mergeRequests.MergeMergeRequestAsync(productId, configId, mergeRequestIid, cancellationToken),
            "Could not merge the merge request.");
    }

    [HttpGet("pipelines")]
    public async Task<IActionResult> GetPipelines(int productId, [FromQuery] int? configId = null, [FromQuery] string? status = null, [FromQuery] string? reference = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        var result = await _pipelines.GetPipelinesAsync(productId, configId, status, reference, page, pageSize, cancellationToken);
        return Respond(result, ItemsBody);
    }

    [HttpGet("pipelines/{configId:int}/{pipelineId:long}")]
    public async Task<IActionResult> GetPipelineDetail(int productId, int configId, long pipelineId, CancellationToken cancellationToken)
    {
        var result = await _pipelines.GetPipelineDetailAsync(productId, configId, pipelineId, cancellationToken);
        return Respond(result, notFoundMessage: "Pipeline not found");
    }

    [HttpGet("pipelines/{configId:int}/{pipelineId:long}/jobs")]
    public async Task<IActionResult> GetPipelineJobs(int productId, int configId, long pipelineId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _pipelines.GetPipelineJobsAsync(productId, configId, pipelineId, cancellationToken);
            return Respond(result, ItemsBody, notFoundMessage: "Pipeline not found");
        }
        catch (HttpRequestException ex)
        {
            // Expose only numeric upstream status, never the provider body, URL or credential.
            return StatusCode(502, new { code = "gitlab_upstream_error", upstreamStatus = (int?)ex.StatusCode });
        }
    }

    [HttpGet("jobs/{configId:int}/{jobId:long}/trace")]
    public async Task<IActionResult> GetJobTrace(int productId, int configId, long jobId, [FromQuery] int maxBytes = 200000, CancellationToken cancellationToken = default)
    {
        var result = await _pipelines.GetJobTraceAsync(productId, configId, jobId, maxBytes, cancellationToken);
        return Respond(result, notFoundMessage: "Job log not found");
    }

    [HttpPost("jobs/{configId:int}/{jobId:long}/retry")]
    public async Task<IActionResult> RetryJob(int productId, int configId, long jobId, CancellationToken cancellationToken)
    {
        var result = await _pipelines.RetryJobAsync(productId, configId, jobId, cancellationToken);
        return Respond(result, notFoundMessage: "Job not found");
    }

    [HttpPost("jobs/{configId:int}/{jobId:long}/play")]
    public async Task<IActionResult> PlayJob(int productId, int configId, long jobId, CancellationToken cancellationToken)
    {
        var result = await _pipelines.PlayJobAsync(productId, configId, jobId, cancellationToken);
        return Respond(result, notFoundMessage: "Job not found");
    }

    [HttpPost("pipelines/{configId:int}/{pipelineId:long}/cancel")]
    public async Task<IActionResult> CancelPipeline(int productId, int configId, long pipelineId, CancellationToken cancellationToken)
    {
        var result = await _pipelines.CancelPipelineAsync(productId, configId, pipelineId, cancellationToken);
        return Respond(result, notFoundMessage: "Pipeline not found");
    }

    [HttpGet("permissions/configs")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetEffectiveConfigs(int productId, CancellationToken cancellationToken = default)
    {
        var result = await _permissions.GetEffectiveConfigsAsync(productId, cancellationToken);
        return this.ToActionResult(result, forbidWithoutBody: true);
    }

    [HttpGet("permissions/effective")]
    public async Task<IActionResult> GetEffectivePermissions(int productId, [FromQuery] int? configId = null, CancellationToken cancellationToken = default)
    {
        var result = await _permissions.GetCurrentUserEffectivePermissionsAsync(productId, configId, cancellationToken);
        return Respond(result, ItemsBody);
    }

    [HttpGet("merge-requests/{configId:int}/{mergeRequestIid:int}/discussions")]
    public async Task<IActionResult> GetMergeRequestDiscussions(int productId, int configId, int mergeRequestIid, CancellationToken cancellationToken)
    {
        var result = await _mergeRequests.GetMergeRequestDiscussionsAsync(productId, configId, mergeRequestIid, cancellationToken);
        return Respond(result, ItemsBody, notFoundMessage: "Merge request not found");
    }

    [HttpPost("merge-requests/{configId:int}/{mergeRequestIid:int}/discussions")]
    public async Task<IActionResult> CreateMergeRequestDiscussion(int productId, int configId, int mergeRequestIid, [FromBody] CreateGitLabDiscussionRequest request, CancellationToken cancellationToken)
    {
        var result = await _mergeRequests.CreateMergeRequestDiscussionAsync(productId, configId, mergeRequestIid, request, cancellationToken);
        return Respond(result, notFoundMessage: "Merge request not found");
    }

    [HttpPost("merge-requests/{configId:int}/{mergeRequestIid:int}/discussions/{discussionId}/notes")]
    public async Task<IActionResult> ReplyToDiscussion(int productId, int configId, int mergeRequestIid, string discussionId, [FromBody] CreateGitLabDiscussionRequest request, CancellationToken cancellationToken)
    {
        var result = await _mergeRequests.ReplyToDiscussionAsync(productId, configId, mergeRequestIid, discussionId, request, cancellationToken);
        return Respond(result, notFoundMessage: "Discussion not found");
    }

    [HttpPut("merge-requests/{configId:int}/{mergeRequestIid:int}/discussions/{discussionId}/notes/{noteId:long}/resolve")]
    public async Task<IActionResult> ResolveDiscussion(int productId, int configId, int mergeRequestIid, string discussionId, long noteId, [FromBody] ResolveGitLabDiscussionRequest request, CancellationToken cancellationToken)
    {
        var result = await _mergeRequests.ResolveDiscussionAsync(productId, configId, mergeRequestIid, discussionId, noteId, request?.Resolved ?? true, cancellationToken);
        return Respond(result, notFoundMessage: "Discussion not found");
    }

    private async Task<IActionResult> RespondOrFailAsync<T>(Task<OperationResult<T>> operation, string failureMessage, Func<T?, object?>? body = null)
    {
        try
        {
            return Respond(await operation, body);
        }
        catch
        {
            return Failure(failureMessage);
        }
    }

    private IActionResult Respond<T>(OperationResult<T> result, Func<T?, object?>? body = null, string notFoundMessage = "Record not found")
        => this.ToActionResult(result, notFoundMessage: notFoundMessage, forbidWithoutBody: true, serverErrorMessage: "Something went wrong", successValueFactory: body);

    private ObjectResult Failure(string message) => StatusCode(500, new ApiErrorMessageDto { message = message });

    private static object ItemsBody<T>(T? items) => new { items };
}
