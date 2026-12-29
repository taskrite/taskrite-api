using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

// Admission: one durable operation per task version, stored before anything is sent to GitLab.
public sealed partial class TaskBranchWorkflow
{
    private const int MaxBranchPrefixLength = 150;

    /// <summary>
    /// Finds or stores the operation for this task version. Returns an answer when nothing is left to dispatch, otherwise
    /// null with <see cref="Attempt.Operation"/> pending.
    /// </summary>
    private async Task<OperationResult<CreateTaskBranchResponseDto>?> AdmitAsync(CreateTaskBranchRequest request, int userId, Attempt attempt)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        if (!await TaskBranchSchema.IsOperationTableReadyAsync(connection))
            throw new TaskConcurrencyException(503, "branch_workflow_schema_unavailable");
        await using var tx = await connection.BeginLockingTransactionAsync();
        try
        {
            var answer = await AdmitAsync(connection, tx, request, userId, attempt);
            await tx.CommitAsync();
            return answer;
        }
        catch
        {
            await TaskConcurrency.RollbackAsync(tx);
            throw;
        }
    }

    private async Task<OperationResult<CreateTaskBranchResponseDto>?> AdmitAsync(
        DbConnection connection, DbTransaction tx, CreateTaskBranchRequest request, int userId, Attempt attempt)
    {
        // Authorization precedes revision/ledger disclosure. The task row is the admission lock.
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var task = await connection.QuerySingleOrDefaultAsync<AdmittedTask>("""
            SELECT ProductId,BranchName,GitLabIntegrationId,CONVERT(varchar(18),CONVERT(binary(8),ConcurrencyVersion),1) Revision
            FROM Tasks WITH(UPDLOCK,HOLDLOCK) WHERE Id=@TaskId AND IsDeleted=0
            """, request, tx, commandTimeout: CommandTimeoutSeconds);
        if (task is null)
            throw new TaskConcurrencyException(404, "task_not_found");
        await TaskConcurrency.ArmAsync(configuration, connection, tx, request.TaskId, userId, task.Revision);
        await VerifySessionAsync(connection, tx, userId);

        if (request.ExpectedRevision is null)
            throw new TaskConcurrencyException(428, "task_revision_required");
        if (!TaskBranchOperation.IsRevision(request.ExpectedRevision))
            throw new TaskConcurrencyException(400, "task_revision_invalid");
        var expected = Convert.FromHexString(request.ExpectedRevision[2..]);

        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var operation = await connection.QuerySingleOrDefaultAsync<TaskBranchOperation>(
            "SELECT * FROM TaskBranchOperationsV1 WITH(UPDLOCK,HOLDLOCK) WHERE TaskId=@TaskId AND ExpectedVersion=@expected",
            new { request.TaskId, expected }, tx, commandTimeout: CommandTimeoutSeconds);
        attempt.Operation = operation;
        if (operation is not null && operation.ActorUserId != userId)
            throw new TaskConcurrencyException(409, "branch_operation_owned_elsewhere");

        var configId = request.GitLabConfigId ?? operation?.ConfigId ?? task.GitLabIntegrationId;
        var mapping = await FindMappingAsync(connection, tx, task.ProductId, configId);
        if (mapping is null)
            throw new TaskConcurrencyException(400, "gitlab_mapping_unavailable");
        await AuthorizeGitLabAsync(connection, tx, task.ProductId, userId, mapping.Id);

        var requestHash = HashRequest(request, mapping.Id);
        if (operation is not null)
        {
            if (operation.ProductId != task.ProductId || !CryptographicOperations.FixedTimeEquals(operation.RequestHash, requestHash))
                throw new TaskConcurrencyException(409, "branch_operation_payload_conflict");
            if (operation.State == "Completed")
                return OperationResult<CreateTaskBranchResponseDto>.Success(await LoadLinkedResponseAsync(connection, tx, operation));
            // An admitted remote operation is never dispatched again, even after process loss.
            return operation.State == "Pending" ? null : DescribeEarlierOutcome(operation);
        }

        await TaskConcurrency.ArmExpectedAsync(connection, tx, request.TaskId, request.ExpectedRevision, Convert.FromHexString(task.Revision[2..]));
        // A fresh task version must not turn an unresolved remote effect into a second workflow.
        var unresolved = await CountUnresolvedAsync(connection, tx, request);
        if (unresolved > 0)
            throw new TaskConcurrencyException(409, "Unresolved branch operation; no new remote dispatch is allowed.");
        if (!string.IsNullOrWhiteSpace(task.BranchName))
        {
            var linked = await LoadLinkedResponseAsync(connection, tx, new TaskBranchOperation
            {
                TaskId = request.TaskId,
                ProductId = task.ProductId,
                ActorUserId = userId,
                ConfigId = mapping.Id,
                RemoteCreated = false
            });
            linked.OperationId = null;
            linked.Message = "Task branch already linked";
            return OperationResult<CreateTaskBranchResponseDto>.Success(linked);
        }

        var requestedName = request.BranchName?.Trim();
        var prefix = string.IsNullOrEmpty(requestedName) ? "task-" + request.TaskId : requestedName;
        if (!IsValidBranchPrefix(prefix))
            throw new TaskConcurrencyException(400, "branch_name_invalid");
        var operationId = Guid.NewGuid();
        attempt.Operation = new TaskBranchOperation
        {
            OperationId = operationId,
            TaskId = request.TaskId,
            ProductId = task.ProductId,
            ActorUserId = userId,
            ExpectedVersion = expected,
            RequestHash = requestHash,
            ConfigId = mapping.Id,
            MappingHash = TaskBranchOperation.HashMapping(mapping),
            BranchName = TaskBranchOperation.NameBranch(prefix, operationId),
            State = "Pending"
        };
        await InsertOperationAsync(connection, tx, attempt.Operation);
        return null;
    }

    /// <summary>The requested GitLab connection, or the newest active one of the product.</summary>
    private static async Task<ProductGitIntegrationRecord?> FindMappingAsync(DbConnection connection, DbTransaction tx, int productId, int? configId)
    {
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        return await connection.QueryFirstOrDefaultAsync<ProductGitIntegrationRecord>("""
            SELECT TOP(1) Id,ProductId,Provider,BaseUrl,ProjectId,DefaultBranch,IsActive
            FROM Product_Git_Integrations
            WHERE ProductId=@ProductId AND Provider='gitlab' AND IsActive=1 AND (@configId IS NULL OR Id=@configId)
            ORDER BY Id DESC
            """, new { ProductId = productId, configId }, tx, commandTimeout: CommandTimeoutSeconds);
    }

    private static async Task<int> CountUnresolvedAsync(DbConnection connection, DbTransaction tx, CreateTaskBranchRequest request)
    {
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        return await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM TaskBranchOperationsV1 WITH(HOLDLOCK)
            WHERE TaskId=@TaskId AND State IN ('Pending','Dispatching','RemoteSucceeded','Unknown','Conflict','Denied')
            """, request, tx, commandTimeout: CommandTimeoutSeconds);
    }

    private static async Task InsertOperationAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation)
    {
        await connection.ExecuteAsync("""
            INSERT TaskBranchOperationsV1(OperationId,TaskId,ProductId,ActorUserId,ExpectedVersion,RequestHash,ConfigId,MappingHash,BranchName,State,CreatedAt,UpdatedAt)
            VALUES(@OperationId,@TaskId,@ProductId,@ActorUserId,@ExpectedVersion,@RequestHash,@ConfigId,@MappingHash,@BranchName,@State,SYSUTCDATETIME(),SYSUTCDATETIME())
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
    }

    internal static bool IsValidBranchPrefix(string prefix) =>
        prefix.Length <= MaxBranchPrefixLength
        && Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9/_-]*\z")
        && !prefix.Contains("//")
        && !prefix.EndsWith('/');

    private static OperationResult<CreateTaskBranchResponseDto> DescribeEarlierOutcome(TaskBranchOperation operation) => operation.State switch
    {
        "Conflict" => OperationResult<CreateTaskBranchResponseDto>.Conflict("Remote operation exists but the task changed; no reapply."),
        "Denied" => OperationResult<CreateTaskBranchResponseDto>.Forbidden(),
        "Dispatching" => Unfinished(operation, "Unknown"),
        _ => Unfinished(operation, operation.State)
    };

    // Stored with the operation: the members and their order must not change.
    private static byte[] HashRequest(CreateTaskBranchRequest request, int configId) => SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        new { Version = 1, request.TaskId, BranchName = request.BranchName?.Trim() ?? "", ConfigId = configId })));

    private sealed record AdmittedTask(int ProductId, string? BranchName, int? GitLabIntegrationId, string Revision);
}
