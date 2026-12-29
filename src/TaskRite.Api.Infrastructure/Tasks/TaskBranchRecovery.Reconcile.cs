using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

// Reconciliation of one operation: take a lease, look the branch up, link it or leave it for a person.
public sealed partial class TaskBranchRecovery
{
    public async Task<OperationResult<BranchRecoveryStatus>> ReconcileAsync(Guid operationId, int userId, CancellationToken ct = default)
    {
        TaskBranchOperation? operation = null;
        var lease = new Lease();
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(ct);
            await EnsureAvailableAsync(connection, ct);
            operation = await LoadAuthorizedAsync(connection, operationId, userId, ct);
            await EnsureObservedAsync(connection, operation, ct);
            await TryClaimAsync(connection, operation, lease, ct);
            if (lease.IsHeld)
            {
                Claims.Add(1);
                await ResolveAsync(connection, operation, lease.Id, userId, ct);
            }
            return OperationResult<BranchRecoveryStatus>.Success(await ReadStatusAsync(connection, operation, ct));
        }
        catch (TaskConcurrencyException ex)
        {
            await ReleaseAfterFailureAsync(operation, lease, "NeedsReview", "authority_denied");
            return TaskConcurrency.Failure<BranchRecoveryStatus>(ex);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await ReleaseAfterFailureAsync(operation, lease, "Awaiting", "cancelled");
            throw;
        }
        catch
        {
            await ReleaseAfterFailureAsync(operation, lease, "Awaiting", "lookup_or_storage_failure");
            return OperationResult<BranchRecoveryStatus>.ServiceUnavailable("Recovery could not complete; no remote mutation was sent.");
        }
    }

    private static async Task EnsureObservedAsync(DbConnection connection, TaskBranchOperation operation, CancellationToken ct)
    {
        await using var tx = await connection.BeginLockingTransactionAsync();
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var observed = await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM TaskBranchRecoveryV1 WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@OperationId",
            operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (observed == 0)
        {
            await connection.ExecuteAsync("""
                INSERT TaskBranchRecoveryV1(OperationId,Attempts,NextAttemptAt,Status,UpdatedAt)
                VALUES(@OperationId,0,SYSUTCDATETIME(),'Awaiting',SYSUTCDATETIME())
                """, operation, tx, commandTimeout: CommandTimeoutSeconds);
            await AddAuditAsync(connection, tx, operation, "Observed", "intent_observed");
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Takes the lease when the operation is due. A lease can expire, but expiry never grants permission to POST. Stale
    /// holders cannot link or record outcomes.
    /// </summary>
    private static async Task TryClaimAsync(DbConnection connection, TaskBranchOperation operation, Lease lease, CancellationToken ct)
    {
        await using var tx = await connection.BeginLockingTransactionAsync();
        var exhausted = await connection.ExecuteAsync($"""
            UPDATE TaskBranchRecoveryV1 SET Status='NeedsReview',Reason='attempt_budget_exhausted',LeaseId=NULL,LeaseUntil=NULL,UpdatedAt=SYSUTCDATETIME()
            WHERE OperationId=@OperationId AND Attempts>={MaxAttempts} AND (Status='Awaiting' OR Status='Running' AND LeaseUntil<SYSUTCDATETIME())
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (exhausted == 1)
            await AddAuditAsync(connection, tx, operation, "NeedsReview", "attempt_budget_exhausted");

        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var claimed = await connection.ExecuteAsync($"""
            UPDATE r SET Status='Running',LeaseId=@claim,LeaseUntil=DATEADD(second,{LeaseSeconds},SYSUTCDATETIME()),Attempts=Attempts+1,Reason=NULL,UpdatedAt=SYSUTCDATETIME()
            FROM TaskBranchRecoveryV1 r JOIN TaskBranchOperationsV1 o ON o.OperationId=r.OperationId
            WHERE r.OperationId=@OperationId AND r.Attempts<{MaxAttempts}
              AND ((r.Status='Awaiting' AND r.NextAttemptAt<=SYSUTCDATETIME()) OR (r.Status='Running' AND r.LeaseUntil<SYSUTCDATETIME()))
              AND (o.State<>'Dispatching' OR o.UpdatedAt<DATEADD(second,-{DispatchGraceSeconds},SYSUTCDATETIME()))
            """, new { operation.OperationId, claim = lease.Id }, tx, commandTimeout: CommandTimeoutSeconds);
        if (claimed == 1)
        {
            // Set before the commit: when the commit fails with an unknown result, the lease must still be released.
            lease.IsHeld = true;
            await AddAuditAsync(connection, tx, operation, "Claimed", "read_only_lookup");
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>Looks the branch up in GitLab and records what follows from it: linked, retry later, or needs a person.</summary>
    private async Task ResolveAsync(DbConnection connection, TaskBranchOperation operation, Guid claim, int userId, CancellationToken ct)
    {
        Task FinishAsync(string status, string reason, string? sha = null) =>
            TaskBranchRecovery.FinishAsync(connection, operation, claim, status, reason, sha, ct);

        var recovery = await connection.QuerySingleAsync<RecoveryProgress>(
            "SELECT Attempts,ApprovedSha FROM TaskBranchRecoveryV1 WHERE OperationId=@OperationId", operation, commandTimeout: CommandTimeoutSeconds);
        if (operation.State == "Completed")
        {
            await FinishAsync("Completed", "already_completed");
            return;
        }
        if (operation.State == "Rejected")
        {
            await FinishAsync("NeedsReview", "provider_rejected");
            return;
        }

        var problem = await FindTaskProblemAsync(connection, operation);
        if (!operation.OwnsBranchName())
            problem = "operation_identity_mismatch";
        var mapping = await gitLabConnections.GetProductConfigWithTokenAsync(operation.ProductId, operation.ConfigId);
        if (mapping is null || !operation.IsPinnedTo(mapping))
            problem = "mapping_changed";
        if (problem is not null)
        {
            await FinishAsync("NeedsReview", problem);
            return;
        }

        // Current permission/session is rechecked before even a read-only external call.
        await LoadAuthorizedAsync(connection, operation.OperationId, userId, ct);
        var lookup = await gitLabBranches.LookupBranchWithPinnedConfigAsync(mapping!, operation.BranchName, ct);
        if (lookup.State == "Unknown")
        {
            if (recovery.Attempts >= MaxAttempts)
                await FinishAsync("NeedsReview", "attempt_budget_exhausted");
            else
                await FinishAsync("Awaiting", "lookup_unavailable");
            return;
        }
        if (lookup.State != "Found" || lookup.BranchName != operation.BranchName)
        {
            await FinishAsync("NeedsReview", "remote_absence_not_creation_proof");
            return;
        }

        var acknowledgedSha = await IsCreationAcknowledgedAsync(connection, operation) ? operation.RemoteSha : null;
        if (FindOwnershipProblem(operation.State, recovery.ApprovedSha, acknowledgedSha, lookup.Sha) is { } ownershipProblem)
        {
            await FinishAsync("NeedsReview", ownershipProblem, lookup.Sha);
            return;
        }

        await LoadAuthorizedAsync(connection, operation.OperationId, userId, ct);
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var saved = await connection.ExecuteAsync("""
            UPDATE o SET RemoteSha=@sha,UpdatedAt=SYSUTCDATETIME()
            FROM TaskBranchOperationsV1 o JOIN TaskBranchRecoveryV1 r ON r.OperationId=o.OperationId
            WHERE o.OperationId=@OperationId AND o.State<>'Completed' AND r.LeaseId=@claim AND r.LeaseUntil>SYSUTCDATETIME() AND r.Status='Running'
            """, new { operation.OperationId, claim, sha = lookup.Sha }, commandTimeout: CommandTimeoutSeconds);
        if (saved != 1)
            return;
        var linked = await workflow.CompleteRecoveredAsync(operation.OperationId, claim, userId, ct);
        if (linked.Succeeded)
            await FinishAsync("Completed", "linked", lookup.Sha);
        else
            await FinishAsync("NeedsReview", linked.ErrorType == OperationErrorType.Conflict ? "task_cas_conflict" : "link_denied_or_unavailable", lookup.Sha);
    }

    private static async Task<string?> FindTaskProblemAsync(DbConnection connection, TaskBranchOperation operation)
    {
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var task = await connection.QuerySingleOrDefaultAsync<TaskScope>("""
            SELECT ProductId,IsDeleted,CONVERT(varchar(18),CONVERT(binary(8),ConcurrencyVersion),1) Revision FROM Tasks WHERE Id=@TaskId
            """, operation, commandTimeout: CommandTimeoutSeconds);
        if (task is null || task.IsDeleted)
            return "task_deleted";
        if (task.ProductId != operation.ProductId)
            return "task_scope_changed";
        return task.Revision != operation.FormatExpectedRevision() ? "task_revision_changed" : null;
    }

    private static async Task<bool> IsCreationAcknowledgedAsync(DbConnection connection, TaskBranchOperation operation)
    {
        if (operation.RemoteSha is null)
            return false;
        var proof = operation.HashCreationProof(operation.RemoteSha);
        return await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM TaskBranchRecoveryAuditV1
            WHERE OperationId=@OperationId AND Event='CreationAcknowledged' AND Reason='provider201_exact_identity' AND LookupSha=@RemoteSha AND EvidenceHash=@proof
            """, new { operation.OperationId, operation.RemoteSha, proof }, commandTimeout: CommandTimeoutSeconds) > 0;
    }

    /// <summary>
    /// Why the branch found in GitLab may not be linked, or null when it is the one this operation created. The SHA must
    /// have been approved by an operator or acknowledged at creation; a stored SHA alone is not proof.
    /// </summary>
    internal static string? FindOwnershipProblem(string operationState, string? approvedSha, string? acknowledgedSha, string? foundSha)
    {
        if (operationState == "Denied" && approvedSha is null)
            return "prior_authority_denial";
        var expectedSha = approvedSha ?? acknowledgedSha;
        if (expectedSha is null)
            return "remote_ownership_unproven";
        return string.Equals(expectedSha, foundSha, StringComparison.Ordinal) ? null : "remote_sha_changed";
    }

    /// <summary>Gives the lease back with an outcome. Does nothing when the lease was lost.</summary>
    private static async Task FinishAsync(
        DbConnection connection, TaskBranchOperation operation, Guid claim, string status, string reason, string? sha, CancellationToken ct)
    {
        await using var tx = await connection.BeginLockingTransactionAsync();
        // The next attempt waits 10, 20, 40, 80 seconds, then five minutes.
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var finished = await connection.ExecuteAsync($"""
            UPDATE TaskBranchRecoveryV1 SET Status=CASE WHEN @status='Awaiting' AND Attempts>={MaxAttempts} THEN 'NeedsReview' ELSE @status END,Reason=@reason,
                LeaseId=NULL,LeaseUntil=NULL,NextAttemptAt=DATEADD(second,CASE WHEN Attempts<5 THEN POWER(2,Attempts)*5 ELSE 300 END,SYSUTCDATETIME()),UpdatedAt=SYSUTCDATETIME()
            WHERE OperationId=@OperationId AND LeaseId=@claim AND LeaseUntil>SYSUTCDATETIME() AND Status='Running'
            """, new { operation.OperationId, claim, status, reason }, tx, commandTimeout: CommandTimeoutSeconds);
        if (finished == 1)
        {
            await AddAuditAsync(connection, tx, operation, status, reason, sha);
            if (status == "NeedsReview")
                Reviews.Add(1);
            if (status == "Completed")
                Completed.Add(1);
        }
        await tx.CommitAsync(ct);
    }

    private async Task ReleaseAfterFailureAsync(TaskBranchOperation? operation, Lease lease, string status, string reason)
    {
        if (operation is null || !lease.IsHeld)
            return;
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await FinishAsync(connection, operation, lease.Id, status, reason, null, CancellationToken.None);
        }
        catch
        {
            // The lease expires; the durable intent is retained.
        }
    }

    private sealed class Lease
    {
        public Guid Id { get; } = Guid.NewGuid();
        public bool IsHeld { get; set; }
    }

    private sealed record RecoveryProgress(int Attempts, string? ApprovedSha);
    private sealed record TaskScope(int ProductId, bool IsDeleted, string Revision);
}
