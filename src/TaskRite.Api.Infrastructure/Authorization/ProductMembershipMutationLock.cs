using System.Data.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

// Acquire before reading actor/target rows. Transaction ownership releases the gate on
// commit, rollback, cancellation or connection loss. The gate grants no authorization.
public static class ProductMembershipMutationLock
{
    // Readers acquire this before product/user/ticket rows. Parallel ticket writes
    // remain compatible; membership writers already acquire the exclusive gate.
    public static async Task<bool> TryAcquireSharedAsync(DbTransaction transaction, int productId, CancellationToken ct)
        => productId > 0 && await transaction.LockSharedAsync(Resource(productId), Timeout, ct);

    public static async Task<bool> TryAcquireAsync(DbTransaction transaction, int productId, CancellationToken ct)
        => productId > 0 && await transaction.LockAsync(Resource(productId), Timeout, ct);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static string Resource(int productId) => "TaskRite:ProductMembershipMutation:" + productId;
}
