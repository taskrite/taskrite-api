using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskBranchWorkflow
{
    Task<OperationResult<CreateTaskBranchResponseDto>> CompleteRecoveredAsync(Guid operationId, Guid lease, int userId, CancellationToken ct = default) =>
        Task.FromResult(OperationResult<CreateTaskBranchResponseDto>.ServiceUnavailable("Recovery linking unavailable."));
    Task<OperationResult<CreateTaskBranchResponseDto>> ExecuteAsync(CreateTaskBranchRequest request, int userId);
}

public sealed record TaskBranchRemoteOutcome(string State, string? Sha = null, bool? Created = null);

public interface ITaskBranchRemote
{
    Task<TaskBranchRemoteOutcome> CreateAsync(ProductGitIntegrationRecord pinnedConfig, string branchName);
}
