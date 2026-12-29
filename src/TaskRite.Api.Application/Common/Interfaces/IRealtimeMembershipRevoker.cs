namespace TaskRite.Api.Application.Common.Interfaces;

public interface IRealtimeMembershipRevoker
{
    Task<bool> RevokeProductAsync(int productId, int userId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default);

    /// <summary>Runs the deletion; when it succeeds, ends the product's calls and removes everyone from its realtime groups.</summary>
    Task<bool> RevokeDeletedProductAsync(int productId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default);

    Task RevokeChatAsync(int groupId, int userId, Func<Task> mutation, CancellationToken cancellationToken = default);
}
