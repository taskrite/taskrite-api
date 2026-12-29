using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// Resolves branch operations whose outcome is unknown. Runs only inside an authenticated request: no autonomous
/// principal or user impersonation is created. It performs read-only remote lookups; remote CREATE/DELETE is not part of
/// this interface.
/// </summary>
public sealed partial class TaskBranchRecovery(
    IConfiguration configuration,
    IHttpContextAccessor http,
    IAuthSessionValidator sessions,
    IGitLabConnectionStore gitLabConnections,
    IGitLabBranchClient gitLabBranches,
    IGitLabPermissionService permissions,
    ITaskBranchWorkflow workflow) : ITaskBranchRecovery
{
    public const string Flag = "Tasks:BranchReconciliation:Enabled";

    // The table's check constraint allows the same number.
    private const int MaxAttempts = 8;
    private const int LeaseSeconds = 30;
    // A dispatch younger than this may still be waiting for GitLab.
    private const int DispatchGraceSeconds = 120;
    private const int MaxListSize = 50;
    private const int MaxBatchSize = 8;
    private const int MaxEvidenceLength = 160;
    private const int CommandTimeoutSeconds = 5;
    // Stands in for the review revision of an operation the recovery runner has not seen yet.
    private const string UnobservedRevision = "UNOBSERVED";

    private static readonly Meter Meter = new("TaskRite.TaskBranchRecovery", "1");
    private static readonly Counter<long> Claims = Meter.CreateCounter<long>("task_branch_recovery_claims");
    private static readonly Counter<long> Reviews = Meter.CreateCounter<long>("task_branch_recovery_reviews");
    private static readonly Counter<long> Completed = Meter.CreateCounter<long>("task_branch_recovery_completed");

    public static bool Enabled(IConfiguration configuration)
    {
        var value = configuration[Flag];
        if (value is null)
            return false;
        if (!bool.TryParse(value, out var enabled))
            throw new TaskConcurrencyException(503, "recovery_configuration_invalid");
        return enabled;
    }

    public Task<OperationResult<BranchRecoveryStatus>> StatusAsync(Guid operationId, int userId, CancellationToken ct = default) =>
        RunAsync<BranchRecoveryStatus>("Recovery state unavailable.", async connection =>
        {
            var operation = await LoadAuthorizedAsync(connection, operationId, userId, ct, allowOperator: true);
            var observed = await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM TaskBranchRecoveryV1 WHERE OperationId=@OperationId", operation, commandTimeout: CommandTimeoutSeconds);
            if (observed == 0)
            {
                return OperationResult<BranchRecoveryStatus>.Success(new(
                    operation.OperationId, operation.State, "Unobserved", "operator_review_available", 0, UnobservedRevision, operation.RemoteSha));
            }
            return OperationResult<BranchRecoveryStatus>.Success(await ReadStatusAsync(connection, operation, ct));
        }, ct);

    public Task<OperationResult<BranchRecoveryStatus>> DecideAsync(Guid operationId, int userId, BranchRecoveryDecision decision, CancellationToken ct = default) =>
        RunAsync<BranchRecoveryStatus>("Operator decision unavailable.", async connection =>
        {
            var operation = await LoadAuthorizedAsync(connection, operationId, userId, ct, allowOperator: true);
            if (!await CanManageIntegrationAsync(operation.ProductId, operation.ConfigId, ct))
                throw new TaskConcurrencyException(403, "operator_permission_required");
            ValidateDecision(decision, isOriginalActor: operation.ActorUserId == userId);

            await using var tx = await connection.BeginLockingTransactionAsync();
            var version = await LockReviewAsync(connection, tx, operation, decision.ReviewRevision);
            await LockAuthorityAsync(connection, tx, operation.ProductId, userId);
            await LoadAuthorizedAsync(connection, operationId, userId, ct, tx, allowOperator: true);
            if (!await CanManageIntegrationAsync(operation.ProductId, operation.ConfigId, ct))
                throw new TaskConcurrencyException(403, "operator_permission_revoked");

            var evidence = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(decision.EvidenceReference!)));
            var approved = decision.Action == "ApproveLink";
            var changed = await connection.ExecuteAsync("""
                UPDATE TaskBranchRecoveryV1 SET Status=@status,Reason=@reason,ApprovedSha=@sha,EvidenceHash=@evidence,ApprovedBy=@userId,
                    Attempts=0,LeaseId=NULL,LeaseUntil=NULL,NextAttemptAt=SYSUTCDATETIME(),UpdatedAt=SYSUTCDATETIME()
                WHERE OperationId=@OperationId AND ReviewVersion=@version
                  AND ((@action='ApproveLink' AND Status='NeedsReview' AND LeaseId IS NULL)
                    OR (@action='CloseRetained' AND (Status IN('NeedsReview','Awaiting') OR Status='Running' AND LeaseUntil<SYSUTCDATETIME())))
                """,
                new
                {
                    operation.OperationId,
                    version,
                    action = decision.Action,
                    status = approved ? "Awaiting" : "ClosedRetained",
                    reason = approved ? "operator_approved_identity" : "operator_retained_external_effect",
                    sha = approved ? decision.Sha : null,
                    evidence,
                    userId
                }, tx, commandTimeout: CommandTimeoutSeconds);
            if (changed != 1)
                throw new TaskConcurrencyException(409, "review_changed_or_lease_active");
            await AddAuditAsync(connection, tx, operation, decision.Action, "operator_decision", decision.Sha, evidence, userId);
            await tx.CommitAsync(ct);
            return OperationResult<BranchRecoveryStatus>.Success(await ReadStatusAsync(connection, operation, ct));
        }, ct);

    public async Task<OperationResult<IReadOnlyList<BranchRecoveryStatus>>> ListAsync(int productId, int userId, int limit, CancellationToken ct = default)
    {
        if (limit is < 1 or > MaxListSize)
            return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Validation("Review list limit must be1..50.");
        return await RunAsync<IReadOnlyList<BranchRecoveryStatus>>("Review list unavailable.", async connection =>
        {
            await VerifyPrincipalAsync(userId, ct);
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId) || !await CanManageIntegrationAsync(productId, null, ct))
                return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Forbidden();
            // SQL Server only: the branch workflow has no PostgreSQL tables.
            var statuses = await connection.QueryAsync<BranchRecoveryStatus>(new CommandDefinition("""
                SELECT TOP(@limit) o.OperationId,o.State OperationState,COALESCE(r.Status,'Unobserved') RecoveryState,
                    COALESCE(r.Reason,CASE WHEN r.OperationId IS NULL THEN 'operator_review_available' END) Reason,COALESCE(r.Attempts,0) Attempts,
                    COALESCE(CONVERT(varchar(18),CONVERT(binary(8),r.ReviewVersion),1),'UNOBSERVED') ReviewRevision,o.RemoteSha
                FROM TaskBranchOperationsV1 o LEFT JOIN TaskBranchRecoveryV1 r ON r.OperationId=o.OperationId
                WHERE o.ProductId=@productId AND o.State<>'Completed' AND (r.Status IS NULL OR r.Status<>'Completed')
                ORDER BY o.CreatedAt,o.OperationId
                """, new { productId, limit }, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));
            return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Success(statuses.ToArray());
        }, ct);
    }

    public async Task<OperationResult<IReadOnlyList<BranchRecoveryStatus>>> RunBatchAsync(int productId, int userId, int limit, CancellationToken ct = default)
    {
        if (limit is < 1 or > MaxBatchSize)
            return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Validation("Batch limit must be1..8.");
        return await RunAsync<IReadOnlyList<BranchRecoveryStatus>>("Recovery batch unavailable.", async connection =>
        {
            await VerifyPrincipalAsync(userId, ct);
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
                return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Forbidden();
            // SQL Server only: the branch workflow has no PostgreSQL tables.
            var operationIds = await connection.QueryAsync<Guid>(new CommandDefinition("""
                SELECT TOP(@limit) o.OperationId
                FROM TaskBranchOperationsV1 o LEFT JOIN TaskBranchRecoveryV1 r ON r.OperationId=o.OperationId
                WHERE o.ProductId=@productId AND o.ActorUserId=@userId AND o.State<>'Completed'
                  AND (r.OperationId IS NULL OR r.Status='Awaiting' AND r.NextAttemptAt<=SYSUTCDATETIME() OR r.Status='Running' AND r.LeaseUntil<SYSUTCDATETIME())
                ORDER BY o.CreatedAt,o.OperationId
                """, new { limit, productId, userId }, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));
            var results = new List<BranchRecoveryStatus>();
            foreach (var operationId in operationIds)
            {
                ct.ThrowIfCancellationRequested();
                var result = await ReconcileAsync(operationId, userId, ct);
                if (!result.Succeeded)
                    return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.ServiceUnavailable("Batch stopped on an authority/capability failure.");
                results.Add(result.Value!);
            }
            return OperationResult<IReadOnlyList<BranchRecoveryStatus>>.Success(results);
        }, ct);
    }

    /// <summary>Runs an action on an open connection once the feature is known to be available, and maps failures to results.</summary>
    private async Task<OperationResult<T>> RunAsync<T>(string unavailableMessage, Func<DbConnection, Task<OperationResult<T>>> action, CancellationToken ct)
    {
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(ct);
            await EnsureAvailableAsync(connection, ct);
            return await action(connection);
        }
        catch (TaskConcurrencyException ex)
        {
            return TaskConcurrency.Failure<T>(ex);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return OperationResult<T>.ServiceUnavailable(unavailableMessage);
        }
    }

    private async Task EnsureAvailableAsync(DbConnection connection, CancellationToken ct)
    {
        if (!Enabled(configuration)
            || !TaskConcurrency.Enabled(configuration)
            || !await TaskConcurrency.CheckSchemaAsync(connection, ct)
            || !await TaskBranchSchema.IsOperationTableReadyAsync(connection)
            || !await TaskBranchSchema.AreRecoveryTablesReadyAsync(connection))
            throw new TaskConcurrencyException(503, "recovery_capability_unavailable");
    }

    private async Task VerifyPrincipalAsync(int userId, CancellationToken ct)
    {
        var principal = http.HttpContext?.User;
        if (userId <= 0
            || principal?.Identity?.IsAuthenticated != true
            || !int.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actor)
            || actor != userId
            || !await sessions.IsActiveAsync(principal, ct))
            throw new TaskConcurrencyException(401, "session_revoked");
    }

    /// <summary>
    /// Loads an operation of the caller. With <paramref name="allowOperator"/>, someone who manages the GitLab
    /// integration of the product may load it too.
    /// </summary>
    private async Task<TaskBranchOperation> LoadAuthorizedAsync(
        DbConnection connection, Guid operationId, int userId, CancellationToken ct, DbTransaction? tx = null, bool allowOperator = false)
    {
        await VerifyPrincipalAsync(userId, ct);
        var operation = await connection.QuerySingleOrDefaultAsync<TaskBranchOperation>(new CommandDefinition(
            "SELECT * FROM TaskBranchOperationsV1 WHERE OperationId=@operationId",
            new { operationId }, transaction: tx, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));
        if (operation is null)
            throw new TaskConcurrencyException(404, "operation_not_found");

        var isOperator = operation.ActorUserId != userId
            && allowOperator
            && await TaskAccessPolicy.HasProductAccessAsync(connection, operation.ProductId, userId, transaction: tx)
            && await CanManageIntegrationAsync(operation.ProductId, operation.ConfigId, ct);
        if (operation.ActorUserId != userId && !isOperator)
            throw new TaskConcurrencyException(404, "operation_not_found");

        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, operation.ProductId, userId, transaction: tx)
            || !(await permissions.AuthorizeAsync(operation.ProductId, operation.ConfigId, GitLabPermissionKeys.TaskLink, ct)).Succeeded)
            throw new TaskConcurrencyException(403, "operation_forbidden");
        return operation;
    }

    private async Task<bool> CanManageIntegrationAsync(int productId, int? configId, CancellationToken ct) =>
        (await permissions.AuthorizeAsync(productId, configId, GitLabPermissionKeys.IntegrationManage, ct)).Succeeded;

    internal static void ValidateDecision(BranchRecoveryDecision decision, bool isOriginalActor)
    {
        // A different authorized operator can retain an external effect, never impersonate the original actor to link.
        if (decision.Action == "ApproveLink" && !isOriginalActor)
            throw new TaskConcurrencyException(403, "original_actor_required_for_link");
        if (string.IsNullOrWhiteSpace(decision.ReviewRevision))
            throw new TaskConcurrencyException(428, "review_revision_required");
        if ((decision.ReviewRevision != UnobservedRevision && !TaskBranchOperation.IsRevision(decision.ReviewRevision))
            || decision.Action is not ("ApproveLink" or "CloseRetained")
            || string.IsNullOrWhiteSpace(decision.EvidenceReference)
            || decision.EvidenceReference.Length > MaxEvidenceLength)
            throw new TaskConcurrencyException(400, "decision_invalid");
        if (decision.Action == "ApproveLink" && !TaskBranchOperation.IsCommitSha(decision.Sha))
            throw new TaskConcurrencyException(400, "sha_invalid");
    }

    /// <summary>Locks the review and returns the version the decision applies to, creating the review when it was unobserved.</summary>
    private static async Task<byte[]?> LockReviewAsync(DbConnection connection, DbTransaction tx, TaskBranchOperation operation, string reviewRevision)
    {
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var version = await connection.QuerySingleOrDefaultAsync<byte[]>(
            "SELECT CONVERT(binary(8),ReviewVersion) FROM TaskBranchRecoveryV1 WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@OperationId",
            operation, tx, commandTimeout: CommandTimeoutSeconds);
        if ((reviewRevision == UnobservedRevision) != (version is null))
            throw new TaskConcurrencyException(409, "review_changed");
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        var state = await connection.ExecuteScalarAsync<string>(
            "SELECT State FROM TaskBranchOperationsV1 WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@OperationId",
            operation, tx, commandTimeout: CommandTimeoutSeconds);
        if (state == "Completed")
            throw new TaskConcurrencyException(409, "operation_already_completed");
        if (version is not null)
            return Convert.FromHexString(reviewRevision[2..]);

        await connection.ExecuteAsync("""
            INSERT TaskBranchRecoveryV1(OperationId,Attempts,NextAttemptAt,Status,Reason,UpdatedAt)
            VALUES(@OperationId,0,SYSUTCDATETIME(),'NeedsReview','operator_observed_intent',SYSUTCDATETIME())
            """, operation, tx, commandTimeout: CommandTimeoutSeconds);
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        return await connection.ExecuteScalarAsync<byte[]>(
            "SELECT CONVERT(binary(8),ReviewVersion) FROM TaskBranchRecoveryV1 WHERE OperationId=@OperationId",
            operation, tx, commandTimeout: CommandTimeoutSeconds);
    }

    /// <summary>Holds the caller's session, the product and the GitLab permissions, so none can be revoked before the decision commits.</summary>
    private async Task LockAuthorityAsync(DbConnection connection, DbTransaction tx, int productId, int userId)
    {
        var session = Guid.Parse(http.HttpContext!.User.FindFirst("sid")!.Value);
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        await connection.QueryAsync<Guid>(
            "SELECT AuthSessionId FROM RefreshTokens WITH(HOLDLOCK) WHERE UserId=@userId AND AuthSessionId=@session",
            new { userId, session }, tx, commandTimeout: CommandTimeoutSeconds);
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        await connection.QueryAsync<int>(
            "SELECT ID FROM Products WITH(HOLDLOCK) WHERE ID=@ProductId;SELECT Id FROM GitLab_User_Permissions WITH(HOLDLOCK) WHERE Product_ID=@ProductId AND User_ID=@userId",
            new { ProductId = productId, userId }, tx, commandTimeout: CommandTimeoutSeconds);
    }

    private static Task<BranchRecoveryStatus> ReadStatusAsync(DbConnection connection, TaskBranchOperation operation, CancellationToken ct) =>
        // SQL Server only: the branch workflow has no PostgreSQL tables.
        connection.QuerySingleAsync<BranchRecoveryStatus>(new CommandDefinition("""
            SELECT o.OperationId,o.State OperationState,r.Status RecoveryState,r.Reason,r.Attempts,
                CONVERT(varchar(18),CONVERT(binary(8),r.ReviewVersion),1) ReviewRevision,o.RemoteSha
            FROM TaskBranchOperationsV1 o JOIN TaskBranchRecoveryV1 r ON r.OperationId=o.OperationId
            WHERE o.OperationId=@OperationId
            """, operation, commandTimeout: CommandTimeoutSeconds, cancellationToken: ct));

    /// <summary>Adds an audit row in the name of the operation's actor, or of <paramref name="decidedBy"/> for an operator decision.</summary>
    private static Task AddAuditAsync(
        DbConnection connection,
        DbTransaction tx,
        TaskBranchOperation operation,
        string kind,
        string reason,
        string? sha = null,
        string? evidence = null,
        int? decidedBy = null) => connection.ExecuteAsync("""
            INSERT TaskBranchRecoveryAuditV1(OperationId,ActorUserId,Event,Reason,LookupSha,EvidenceHash,CreatedAt)
            VALUES(@OperationId,@ActorUserId,@kind,@reason,@sha,@evidence,SYSUTCDATETIME())
            """,
            new { operation.OperationId, ActorUserId = decidedBy ?? operation.ActorUserId, kind, reason, sha, evidence },
            tx,
            commandTimeout: CommandTimeoutSeconds);

    private DbConnection CreateConnection() => TaskRiteDatabase.From(configuration).CreateConnection();
}
