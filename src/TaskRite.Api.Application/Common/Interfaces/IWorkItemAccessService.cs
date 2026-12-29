namespace TaskRite.Api.Application.Common.Interfaces;

public interface IWorkItemAccessService
{
    Task<int?> GetChatGroupProductIdAsync(int groupId, CancellationToken cancellationToken = default);

    Task<int?> GetTaskProductIdAsync(int taskId, CancellationToken cancellationToken = default);

    Task<int?> GetSupportTicketProductIdAsync(int ticketId, CancellationToken cancellationToken = default);

    Task<bool> CanAccessChatGroupAsync(int groupId, int userId, CancellationToken cancellationToken = default);

    Task<bool> CanAccessChatMessageAsync(int messageId, int userId, CancellationToken cancellationToken = default);

    Task<bool> CanAccessTaskAsync(int taskId, int userId, CancellationToken cancellationToken = default);

    // Conservative fallback for alternate implementations: preserve their object policy.
    async Task<IReadOnlySet<int>> GetReadableTaskIdsAsync(int productId, int userId, IEnumerable<int> taskIds,
        CancellationToken cancellationToken = default)
    {
        var readable = new HashSet<int>();
        if (productId <= 0 || userId <= 0)
            return readable;
        foreach (var id in taskIds.Where(id => id > 0).Distinct())
            if (await GetTaskProductIdAsync(id, cancellationToken) == productId &&
                await CanAccessTaskAsync(id, userId, cancellationToken))
                readable.Add(id);
        return readable;
    }

    Task<bool> CanAccessSupportTicketAsync(int ticketId, int userId, CancellationToken cancellationToken = default);

    Task<bool> CanAccessSupportTicketProductAsync(int productId, int userId, CancellationToken cancellationToken = default);

    Task<bool> CanLinkSupportTicketToChatGroupAsync(int ticketId, int groupId, int userId, CancellationToken cancellationToken = default);
}

