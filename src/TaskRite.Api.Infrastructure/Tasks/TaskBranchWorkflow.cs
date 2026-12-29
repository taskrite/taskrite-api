using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Creates a GitLab branch for a task in durable steps: admit the operation, claim its single dispatch, call GitLab,
/// link the branch to the task. Remote effects are deliberately outside SQL transactions.
/// </summary>
public sealed partial class TaskBranchWorkflow(
    IConfiguration configuration,
    IGitLabConnectionStore gitLab,
    IGitLabPermissionService permissions,
    ITaskBranchRemote remote,
    IRealtimeNotifier hub,
    IHttpContextAccessor http,
    IAuthSessionValidator sessions) : ITaskBranchWorkflow
{
    private const int CommandTimeoutSeconds = 5;

    public async Task<OperationResult<CreateTaskBranchResponseDto>> ExecuteAsync(CreateTaskBranchRequest request, int userId)
    {
        if (userId <= 0)
            return OperationResult<CreateTaskBranchResponseDto>.Unauthorized();
        var attempt = new Attempt();
        try
        {
            if (!TaskConcurrency.Enabled(configuration))
                throw new TaskConcurrencyException(503, "task_concurrency_disabled");

            if (await AdmitAsync(request, userId, attempt) is { } earlierOutcome)
                return earlierOutcome;
            var operation = attempt.Operation!;

            if (!await TryClaimDispatchAsync(operation))
                return Unfinished(operation, "Dispatching");

            var outcome = await CreateRemoteBranchAsync(operation);
            if (outcome.State != "Succeeded" || string.IsNullOrWhiteSpace(outcome.Sha))
            {
                var state = outcome.State == "Rejected" ? "Rejected" : "Unknown";
                await MarkAsync(operation, state);
                return Unfinished(operation, state);
            }
            operation.RemoteSha = outcome.Sha;
            operation.RemoteCreated = outcome.Created;
            return await LinkCreatedBranchAsync(operation);
        }
        catch (TaskConcurrencyException ex)
        {
            if (attempt.Operation is { } failed && failed.State != "Completed")
                await TryMarkAsync(failed, StateAfterFailure(ex.Status));
            return TaskConcurrency.Failure<CreateTaskBranchResponseDto>(ex);
        }
        catch
        {
            // If persistence of an outcome fails, Dispatching survives and must be treated as unknown.
            if (attempt.Operation is { } failed)
                await TryMarkAsync(failed, "Unknown");
            return OperationResult<CreateTaskBranchResponseDto>.ServiceUnavailable("Branch operation outcome requires verification; no blind retry.");
        }
    }

    public async Task<OperationResult<CreateTaskBranchResponseDto>> CompleteRecoveredAsync(Guid operationId, Guid lease, int userId, CancellationToken ct = default)
    {
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(ct);
            if (!TaskBranchRecovery.Enabled(configuration)
                || !TaskConcurrency.Enabled(configuration)
                || !await TaskConcurrency.CheckSchemaAsync(connection, ct)
                || !await TaskBranchSchema.IsOperationTableReadyAsync(connection)
                || !await TaskBranchSchema.AreRecoveryTablesReadyAsync(connection))
                throw new TaskConcurrencyException(503, "recovery_schema_unavailable");

            var operation = await connection.QuerySingleOrDefaultAsync<TaskBranchOperation>(
                "SELECT * FROM TaskBranchOperationsV1 WHERE OperationId=@operationId", new { operationId }, commandTimeout: CommandTimeoutSeconds);
            if (operation is null || operation.ActorUserId != userId)
                throw new TaskConcurrencyException(404, "operation_not_found");
            if (!TaskBranchOperation.IsCommitSha(operation.RemoteSha) || !operation.OwnsBranchName())
                throw new TaskConcurrencyException(409, "remote_identity_unproven");

            await using var tx = await connection.BeginLockingTransactionAsync();
            try
            {
                await VerifyStillAllowedAsync(connection, tx, operation);
                // SQL Server only: the branch workflow has no PostgreSQL tables.
                var heldLeases = await connection.ExecuteScalarAsync<int>("""
                    SELECT COUNT(*) FROM TaskBranchRecoveryV1 WITH(UPDLOCK,HOLDLOCK)
                    WHERE OperationId=@operationId AND LeaseId=@lease AND LeaseUntil>SYSUTCDATETIME() AND Status='Running'
                    """, new { operationId, lease }, tx, commandTimeout: CommandTimeoutSeconds);
                if (heldLeases != 1)
                    throw new TaskConcurrencyException(409, "recovery_lease_lost");

                await LinkTaskAsync(connection, tx, operation, "'Recovered GitLab operation linked'");
                var completed = await connection.ExecuteAsync("""
                    UPDATE TaskBranchOperationsV1 SET State='Completed',CompletedRevision=@CompletedRevision,UpdatedAt=SYSUTCDATETIME()
                    WHERE OperationId=@OperationId AND State<>'Completed'
                    """, operation, tx, commandTimeout: CommandTimeoutSeconds);
                if (completed != 1)
                    throw new TaskConcurrencyException(409, "operation_changed");
                await connection.ExecuteAsync("""
                    INSERT TaskBranchRecoveryAuditV1(OperationId,ActorUserId,Event,Reason,LookupSha,CreatedAt)
                    VALUES(@OperationId,@ActorUserId,'LinkCommitted','original_revision_cas',@RemoteSha,SYSUTCDATETIME())
                    """, operation, tx, commandTimeout: CommandTimeoutSeconds);
                var response = await LoadLinkedResponseAsync(connection, tx, operation);
                await tx.CommitAsync(ct);
                await TryBroadcastAsync(operation, response, ct);
                return OperationResult<CreateTaskBranchResponseDto>.Success(response);
            }
            catch
            {
                await TaskConcurrency.RollbackAsync(tx);
                throw;
            }
        }
        catch (TaskConcurrencyException ex)
        {
            return TaskConcurrency.Failure<CreateTaskBranchResponseDto>(ex);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return OperationResult<CreateTaskBranchResponseDto>.ServiceUnavailable("Recovery link unavailable; no remote mutation sent.");
        }
    }

    /// <summary>Admits one dispatcher, after a fresh check of scope, revision and permission. False when another one won.</summary>
    private async Task<bool> TryClaimDispatchAsync(TaskBranchOperation operation)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        if (TaskBranchRecovery.Enabled(configuration) && !await TaskBranchSchema.AreRecoveryTablesReadyAsync(connection))
            throw new TaskConcurrencyException(503, "recovery_schema_unavailable");
        await using var tx = await connection.BeginLockingTransactionAsync();
        try
        {
            await VerifyStillAllowedAsync(connection, tx, operation);
            await RejectIfUnderRecoveryAsync(connection, tx, operation);
            var claimed = await connection.ExecuteAsync(
                "UPDATE TaskBranchOperationsV1 SET State='Dispatching',UpdatedAt=SYSUTCDATETIME() WHERE OperationId=@OperationId AND State='Pending'",
                operation, tx, commandTimeout: CommandTimeoutSeconds);
            if (claimed != 1)
            {
                await tx.RollbackAsync();
                return false;
            }
            await tx.CommitAsync();
            operation.State = "Dispatching";
            return true;
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    // No DbTransaction or task lock is open while calling the external provider.
    private async Task<TaskBranchRemoteOutcome> CreateRemoteBranchAsync(TaskBranchOperation operation)
    {
        var mapping = await gitLab.GetProductConfigWithTokenAsync(operation.ProductId, operation.ConfigId);
        if (mapping is null || !operation.IsPinnedTo(mapping))
        {
            await MarkAsync(operation, "Conflict");
            throw new TaskConcurrencyException(409, "gitlab_mapping_changed");
        }
        var permission = await permissions.AuthorizeAsync(operation.ProductId, operation.ConfigId, GitLabPermissionKeys.TaskLink);
        if (!permission.Succeeded)
        {
            await MarkAsync(operation, "Denied");
            throw new TaskConcurrencyException(403, "gitlab_permission_revoked");
        }

        try
        {
            return await remote.CreateAsync(mapping, operation.BranchName);
        }
        catch
        {
            // The branch may exist even though the call failed.
            return new("Unknown");
        }
    }

    private async Task<OperationResult<CreateTaskBranchResponseDto>> LinkCreatedBranchAsync(TaskBranchOperation operation)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        // Stored before the link is attempted: the remote effect must be known even when linking fails.
        await connection.ExecuteAsync("""
            UPDATE TaskBranchOperationsV1 SET State='RemoteSucceeded',RemoteSha=@RemoteSha,RemoteCreated=@RemoteCreated,UpdatedAt=SYSUTCDATETIME()
            WHERE OperationId=@OperationId AND State='Dispatching'
            """, operation, commandTimeout: CommandTimeoutSeconds);
        if (TaskBranchRecovery.Enabled(configuration))
        {
            await connection.ExecuteAsync("""
                INSERT TaskBranchRecoveryAuditV1(OperationId,ActorUserId,Event,Reason,LookupSha,EvidenceHash,CreatedAt)
                VALUES(@OperationId,@ActorUserId,'CreationAcknowledged','provider201_exact_identity',@RemoteSha,@proof,SYSUTCDATETIME())
                """,
                new { operation.OperationId, operation.ActorUserId, operation.RemoteSha, proof = operation.HashCreationProof(operation.RemoteSha!) },
                commandTimeout: CommandTimeoutSeconds);
        }

        await using var tx = await connection.BeginLockingTransactionAsync();
        try
        {
            await VerifyStillAllowedAsync(connection, tx, operation);
            await RejectIfUnderRecoveryAsync(connection, tx, operation);
            await LinkTaskAsync(connection, tx, operation, "N'Durable GitLab operation linked'");
            await connection.ExecuteAsync("""
                UPDATE TaskBranchOperationsV1 SET State='Completed',CompletedRevision=@CompletedRevision,UpdatedAt=SYSUTCDATETIME()
                WHERE OperationId=@OperationId AND State='RemoteSucceeded'
                """, operation, tx, commandTimeout: CommandTimeoutSeconds);
            operation.State = "Completed";
            var response = await LoadLinkedResponseAsync(connection, tx, operation);
            await tx.CommitAsync();
            await TryBroadcastAsync(operation, response);
            return OperationResult<CreateTaskBranchResponseDto>.Success(response);
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    /// <summary>
    /// Writes the branch to the task with a history row and reads the new task revision into the operation.
    /// <paramref name="historyNoteLiteral"/> is a constant SQL string literal, never user input.
    /// </summary>
    private async Task LinkTaskAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation, string historyNoteLiteral)
    {
        await connection.ExecuteAsync($"""
            UPDATE Tasks SET BranchName=@BranchName,BranchStartSha=@RemoteSha,GitLabIntegrationId=@ConfigId,UpdatedAt={TurkeySqlTime.Now},UpdatedBy=@ActorUserId
            WHERE Id=@TaskId AND IsDeleted=0
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        await connection.ExecuteAsync($"""
            INSERT Task_History(Task_ID,Action_Type,Field_Changed,New_Value,Actor_User_ID,Actor_Name,Notes,Created_At)
            VALUES(@TaskId,'Field Updated','BranchName',@BranchName,@ActorUserId,'User',{historyNoteLiteral},{TurkeySqlTime.Now})
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        operation.CompletedRevision = await TaskConcurrency.ReadAsync(configuration, connection, operation.TaskId, tx);
    }

    /// <summary>Checks again, under the task lock, everything the operation was admitted with: revision, session, product, GitLab connection and permission.</summary>
    private async Task VerifyStillAllowedAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation)
    {
        await TaskConcurrency.ArmAsync(configuration, connection, tx, operation.TaskId, operation.ActorUserId, operation.FormatExpectedRevision());
        await VerifySessionAsync(connection, tx, operation.ActorUserId);
        var productId = await connection.ExecuteScalarAsync<int>("SELECT ProductId FROM Tasks WHERE Id=@TaskId", operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (productId != operation.ProductId)
            throw new TaskConcurrencyException(409, "task_scope_changed");
        var mapping = await connection.QuerySingleOrDefaultAsync<ProductGitIntegrationRecord>("""
            SELECT Id,ProductId,Provider,BaseUrl,ProjectId,DefaultBranch,IsActive
            FROM Product_Git_Integrations WHERE Id=@ConfigId AND ProductId=@ProductId AND IsActive=1
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (mapping is null || !operation.IsPinnedTo(mapping))
            throw new TaskConcurrencyException(409, "gitlab_mapping_changed");
        await AuthorizeGitLabAsync(connection, tx, operation.ProductId, operation.ActorUserId, operation.ConfigId);
    }

    // Recovery ownership/terminal decisions fence the original inline POST path too.
    // This range lock and the state change that follows share the task admission transaction.
    private async Task RejectIfUnderRecoveryAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation)
    {
        if (!TaskBranchRecovery.Enabled(configuration))
            return;
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var recoveries = await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM TaskBranchRecoveryV1 WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@OperationId",
            operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (recoveries > 0)
            throw new TaskConcurrencyException(409, "branch_operation_under_recovery");
    }

    private async Task VerifySessionAsync(DbConnection connection, DbTransaction tx, int userId)
    {
        var principal = http.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true
            || !int.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actor) || actor != userId
            || !Guid.TryParse(principal.FindFirst("sid")?.Value, out var session))
            throw new TaskConcurrencyException(401, "session_required");
        // Keep session revocation ordered with dispatch/link admission. The existing validator remains authoritative.
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        await connection.QueryAsync<Guid>(
            "SELECT AuthSessionId FROM RefreshTokens WITH(HOLDLOCK) WHERE UserId=@userId AND AuthSessionId=@session",
            new { userId, session }, tx, commandTimeout: CommandTimeoutSeconds);
        if (!await sessions.IsActiveAsync(principal))
            throw new TaskConcurrencyException(401, "session_revoked");
    }

    private async Task AuthorizeGitLabAsync(DbConnection connection, DbTransaction tx, int productId, int userId, int configId)
    {
        // Hold the permission range; the existing policy resolver remains the authority.
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        await connection.QueryAsync<int>(
            "SELECT Id FROM GitLab_User_Permissions WITH(HOLDLOCK) WHERE Product_ID=@productId AND User_ID=@userId",
            new { productId, userId }, tx, commandTimeout: CommandTimeoutSeconds);
        if (!(await permissions.AuthorizeAsync(productId, configId, GitLabPermissionKeys.TaskLink)).Succeeded)
            throw new TaskConcurrencyException(403, "gitlab_forbidden");
    }

    private static async Task<CreateTaskBranchResponseDto> LoadLinkedResponseAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation)
    {
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var task = await connection.QuerySingleAsync<LinkedBranchTaskDto>("""
            SELECT (SELECT Status FROM ProductColumns WHERE Id=t.ProductColumnId) AS Status,t.CreatedAt,t.UpdatedAt,Id,ProductId,Title,Description,
                Priority,Assignee,AssigneeId,AssigneePrincipalId,CONVERT(varchar(10),DueDate,23) DueDate,Tags,StoryPoints,BacklogOrder,
                BranchName,BranchStartSha,ProductColumnId,SprintRevision,CONVERT(varchar(18),CONVERT(binary(8),ConcurrencyVersion),1) Revision
            FROM Tasks t WHERE Id=@TaskId AND IsDeleted=0
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        task.SprintIds = (await connection.QueryAsync<int>(
            "SELECT SprintId FROM TaskSprintAssignments WHERE TaskId=@TaskId AND IsDeleted=0",
            operation, tx, commandTimeout: CommandTimeoutSeconds)).ToList();
        return new()
        {
            TaskId = operation.TaskId,
            BranchName = task.BranchName,
            BranchStartSha = task.BranchStartSha,
            Revision = task.Revision,
            Task = task,
            OperationId = operation.OperationId,
            OperationState = "Completed",
            RemoteBranchCreated = operation.RemoteCreated == true,
            RemoteOutcomeKnown = true,
            GitLabConfigId = operation.ConfigId,
            Message = "Task branch linked"
        };
    }

    private async Task TryBroadcastAsync(TaskBranchOperation operation, CreateTaskBranchResponseDto response, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(SignalRGroupNames.Product(operation.ProductId)).SendAsync("TaskUpdated", response.Task, ct);
        }
        catch
        {
            // SQL state is authoritative; no claim of durable hub delivery.
        }
    }

    private async Task MarkAsync(TaskBranchOperation operation, string state)
    {
        await using var connection = CreateConnection();
        await connection.ExecuteAsync(
            "UPDATE TaskBranchOperationsV1 SET State=@state,UpdatedAt=SYSUTCDATETIME() WHERE OperationId=@OperationId AND State<>'Completed'",
            new { operation.OperationId, state }, commandTimeout: CommandTimeoutSeconds);
        operation.State = state;
    }

    private async Task TryMarkAsync(TaskBranchOperation operation, string state)
    {
        try
        {
            await MarkAsync(operation, state);
        }
        catch
        {
            // Durable prior state is retained for recovery.
        }
    }

    internal static string StateAfterFailure(int status) => status switch
    {
        401 or 403 => "Denied",
        409 => "Conflict",
        _ => "Unknown"
    };

    private static OperationResult<CreateTaskBranchResponseDto> Unfinished(TaskBranchOperation operation, string state) =>
        OperationResult<CreateTaskBranchResponseDto>.Success(new()
        {
            TaskId = operation.TaskId,
            OperationId = operation.OperationId,
            OperationState = state,
            RemoteOutcomeKnown = state == "Rejected",
            Message = "Remote outcome/link is not completed; verify this operation before further action."
        });

    private DbConnection CreateConnection() => TaskRiteDatabase.From(configuration).CreateConnection();

    /// <summary>Holds the operation as soon as it is known, so a failure at any later point can mark it.</summary>
    private sealed class Attempt
    {
        public TaskBranchOperation? Operation { get; set; }
    }
}
