using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Tasks;

public sealed record BranchRecoveryStatus(Guid OperationId, string OperationState, string RecoveryState, string? Reason, int Attempts, string ReviewRevision, string? RemoteSha);

public sealed record BranchRecoveryDecision(string ReviewRevision, string Action, string? Sha = null, string? EvidenceReference = null);

/// <summary>Finds out what happened to branch operations whose outcome is unknown, and lets an operator decide the rest.</summary>
public interface ITaskBranchRecovery
{
    Task<OperationResult<IReadOnlyList<BranchRecoveryStatus>>> ListAsync(int productId, int userId, int limit, CancellationToken ct = default);
    Task<OperationResult<BranchRecoveryStatus>> ReconcileAsync(Guid operationId, int userId, CancellationToken ct = default);
    Task<OperationResult<BranchRecoveryStatus>> StatusAsync(Guid operationId, int userId, CancellationToken ct = default);
    Task<OperationResult<BranchRecoveryStatus>> DecideAsync(Guid operationId, int userId, BranchRecoveryDecision decision, CancellationToken ct = default);
    Task<OperationResult<IReadOnlyList<BranchRecoveryStatus>>> RunBatchAsync(int productId, int userId, int limit, CancellationToken ct = default);
}
