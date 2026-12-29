using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskDevelopmentService : ITaskDevelopmentService
{
    private readonly TaskRiteDatabase _database;
    private readonly ITaskBranchWorkflow? _branchWorkflow;
    private readonly IConfiguration _configuration;
    private readonly IGitLabBranchClient _gitLabIntegrationService;
    private readonly IGitLabPermissionService _gitLabPermissionService;
    private readonly ILogger<TaskDevelopmentService> _logger;

    public TaskDevelopmentService(
        IConfiguration configuration,
        IGitLabBranchClient gitLabIntegrationService,
        IGitLabPermissionService gitLabPermissionService,
        ILogger<TaskDevelopmentService> logger,
        ITaskBranchWorkflow? branchWorkflow = null)
    {
        _configuration = configuration;
        _branchWorkflow = branchWorkflow;
        _database = TaskRiteDatabase.From(configuration);
        _gitLabIntegrationService = gitLabIntegrationService;
        _gitLabPermissionService = gitLabPermissionService;
        _logger = logger;
    }

    public async Task<OperationResult<IReadOnlyList<TaskGitCommitDto>>> GetGitCommitsAsync(int taskId, int userId)
    {
        try
        {
            if (userId == 0)
            {
                return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Unauthorized("Invalid token");
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await connection.QueryFirstOrDefaultAsync<LinkedTask>(@"
                SELECT Id, ProductId, BranchName, BranchStartSha, GitLabIntegrationId
                FROM Tasks
                WHERE Id = @Id AND IsDeleted = 0",
                new { Id = taskId });

            if (task == null)
            {
                return OperationResult<IReadOnlyList<TaskGitCommitDto>>.NotFound();
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Forbidden();
            }

            if (string.IsNullOrWhiteSpace(task.BranchName))
            {
                return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Success(Array.Empty<TaskGitCommitDto>());
            }

            var gitLabAccess = await _gitLabPermissionService.AuthorizeAsync(
                task.ProductId,
                task.GitLabIntegrationId,
                GitLabPermissionKeys.RepositoryView);
            if (!gitLabAccess.Succeeded)
            {
                return gitLabAccess.ToFailure<IReadOnlyList<TaskGitCommitDto>>();
            }

            if (!string.IsNullOrWhiteSpace(task.BranchStartSha))
            {
                var commits = await _gitLabIntegrationService.GetBranchCommitsSinceAsync(
                    task.ProductId,
                    task.BranchName,
                    task.BranchStartSha,
                    task.GitLabIntegrationId);

                return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Success(commits);
            }

            var legacyCommits = await _gitLabIntegrationService.GetBranchCommitsAsync(
                task.ProductId,
                task.BranchName,
                task.GitLabIntegrationId);

            return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Success(legacyCommits);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Task GetGitCommits failed", FailureCode.Of(ex));
            return OperationResult<IReadOnlyList<TaskGitCommitDto>>.Conflict("Could not load task commits");
        }
    }

    public async Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync(CreateTaskBranchRequest request, int userId)
    {
        try
        {
            if (request.TaskId <= 0)
            {
                return OperationResult<CreateTaskBranchResponseDto>.Validation("Select a valid task!");
            }

            if (userId == 0)
            {
                return OperationResult<CreateTaskBranchResponseDto>.Unauthorized("Invalid token");
            }

            if (TaskConcurrency.Enabled(_configuration))
            {
                return _branchWorkflow is null
                    ? OperationResult<CreateTaskBranchResponseDto>.ServiceUnavailable("Conditional branch workflow unavailable.")
                    : await _branchWorkflow.ExecuteAsync(request, userId);
            }

            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            var task = await connection.QueryFirstOrDefaultAsync<LinkedTask>(@"
                SELECT Id, ProductId, Title, BranchName, BranchStartSha, GitLabIntegrationId
                FROM Tasks
                WHERE Id = @Id AND IsDeleted = 0",
                new { Id = request.TaskId });

            if (task == null)
            {
                return OperationResult<CreateTaskBranchResponseDto>.NotFound("Task not found");
            }

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId))
            {
                return OperationResult<CreateTaskBranchResponseDto>.Forbidden();
            }

            var selectedConfigId = request.GitLabConfigId ?? task.GitLabIntegrationId;
            var gitLabAccess = await _gitLabPermissionService.AuthorizeAsync(
                task.ProductId,
                selectedConfigId,
                GitLabPermissionKeys.TaskLink);
            if (!gitLabAccess.Succeeded)
            {
                return gitLabAccess.ToFailure<CreateTaskBranchResponseDto>();
            }

            if (!string.IsNullOrWhiteSpace(task.BranchName))
            {
                return OperationResult<CreateTaskBranchResponseDto>.Success(new CreateTaskBranchResponseDto
                {
                    TaskId = request.TaskId,
                    BranchName = task.BranchName,
                    BranchStartSha = task.BranchStartSha,
                    RemoteBranchCreated = false,
                    Message = "The task branch is already linked"
                });
            }

            var branchName = string.IsNullOrWhiteSpace(request.BranchName)
                ? BuildTaskBranchName(request.TaskId, task.Title)
                : request.BranchName.Trim();

            var branchResult = await _gitLabIntegrationService.CreateBranchIfConfiguredAsync(
                task.ProductId,
                branchName,
                selectedConfigId);

            if (branchResult == null)
            {
                return OperationResult<CreateTaskBranchResponseDto>.Validation("A branch cannot be linked without a GitLab connection.");
            }

            if (!branchResult.Success)
            {
                return OperationResult<CreateTaskBranchResponseDto>.Conflict("Could not create the branch");
            }

            // GitLab may resolve the requested name to another one; the task stores the name GitLab reports.
            if (!string.IsNullOrWhiteSpace(branchResult.BranchName))
            {
                branchName = branchResult.BranchName;
            }

            await using var dbTx = await connection.BeginTransactionAsync();
            var tx = dbTx;
            try
            {
                await LinkBranchAsync(connection, tx, task, userId, selectedConfigId, branchName, branchResult);
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                _logger.LogError(
                    "GitLab branch was created or resolved, but TaskRite DB branch link failed. TaskId={TaskId}, ProductId={ProductId}, GitLabConfigId={GitLabConfigId}, BranchName={BranchName}, RemoteBranchCreated={RemoteBranchCreated}, BranchStartSha={BranchStartSha}",
                    request.TaskId,
                    task.ProductId,
                    selectedConfigId,
                    branchName,
                    branchResult.RemoteBranchCreated,
                    branchResult.StartSha);
                throw;
            }

            return OperationResult<CreateTaskBranchResponseDto>.Success(new CreateTaskBranchResponseDto
            {
                TaskId = request.TaskId,
                BranchName = branchName,
                BranchStartSha = branchResult.StartSha,
                RemoteBranchCreated = branchResult.RemoteBranchCreated,
                Message = "Task branch created"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Task CreateBranch failed", FailureCode.Of(ex));
            return OperationResult<CreateTaskBranchResponseDto>.Conflict("Could not create the task branch");
        }
    }

    /// <summary>Stores the branch on the task and records it in the history.</summary>
    private static async Task LinkBranchAsync(
        DbConnection connection,
        DbTransaction tx,
        LinkedTask task,
        int userId,
        int? configId,
        string branchName,
        GitLabBranchCreateResult branch)
    {
        await connection.ExecuteAsync($@"
            UPDATE Tasks
            SET BranchName = @BranchName,
                BranchStartSha = @BranchStartSha,
                GitLabIntegrationId = @GitLabIntegrationId,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @Id",
            new
            {
                task.Id,
                BranchName = branchName,
                BranchStartSha = branch.StartSha,
                GitLabIntegrationId = configId,
                UserId = userId
            },
            tx);

        var actor = await TaskHistoryWriter.GetActorAsync(connection, userId, tx);
        await TaskHistoryWriter.AddAsync(
            connection,
            actor,
            task.Id,
            "Field Updated",
            "BranchName",
            task.BranchName,
            branchName,
            branch.RemoteBranchCreated
                ? $"Branch created for the task. Start SHA: {branch.StartSha}, GitLabConfigId: {configId}"
                : $"Branch name assigned to the task. GitLabConfigId: {configId}",
            tx);
    }


    /// <summary>"42-odeme-ekrani" from the task id and title: Turkish letters become ASCII, everything else a dash.</summary>
    internal static string BuildTaskBranchName(int taskId, string? title)
    {
        var raw = string.IsNullOrWhiteSpace(title) ? $"task-{taskId}" : $"{taskId}-{title.Trim().ToLowerInvariant()}";

        var normalized = raw
            .Replace("ı", "i")
            .Replace("İ", "i")
            .Replace("ğ", "g")
            .Replace("Ğ", "g")
            .Replace("ü", "u")
            .Replace("Ü", "u")
            .Replace("ş", "s")
            .Replace("Ş", "s")
            .Replace("ö", "o")
            .Replace("Ö", "o")
            .Replace("ç", "c")
            .Replace("Ç", "c");

        normalized = Regex.Replace(normalized, @"[^a-z0-9\-_]+", "-");
        normalized = Regex.Replace(normalized, @"-+", "-").Trim('-');

        return string.IsNullOrWhiteSpace(normalized) ? $"task-{taskId}" : normalized;
    }

    private sealed class LinkedTask
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string? Title { get; set; }
        public string? BranchName { get; set; }
        public string? BranchStartSha { get; set; }
        public int? GitLabIntegrationId { get; set; }
    }
}
