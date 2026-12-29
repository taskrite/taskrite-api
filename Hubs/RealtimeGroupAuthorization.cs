using Dapper;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Hubs;

public sealed record RealtimeGroupScope(int? ProductId, int? ChatGroupId = null, CdnRealtimeEvent? FileEvent = null);
public interface IRealtimeGroupAuthorization
{
    Task<RealtimeGroupScope?> AuthorizeAsync(string group, int userId, CancellationToken cancellationToken);
    Task<bool> CanReceiveAsync(string methodName, RealtimeGroupScope scope, int userId, CancellationToken cancellationToken);
}

// Fresh SQL, deliberately not the short-lived product access cache.
public sealed class RealtimeGroupAuthorization(IConfiguration configuration, IServiceScopeFactory scopes) : IRealtimeGroupAuthorization
{
    public async Task<bool> CanReceiveAsync(string methodName, RealtimeGroupScope scope, int userId, CancellationToken cancellationToken)
    {
        if (methodName is "CdnFileUploaded" or "CdnFileDeleted")
            return await CanReceiveFileEventAsync(scope, userId, cancellationToken);
        // REST task reads already use TaskAccessPolicy. Do not impose task roles on chat,
        // product configuration or presence; those retain their own eligibility contracts.
        if (!methodName.StartsWith("Task", StringComparison.Ordinal))
            return true;
        if (scope.ProductId is not > 0)
            return false;
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        return await TaskAccessPolicy.HasProductAccessAsync(connection, scope.ProductId.Value, userId, cancellationToken);
    }

    /// <summary>A file event reaches only those who may open the item that the file is attached to.</summary>
    private async Task<bool> CanReceiveFileEventAsync(RealtimeGroupScope scope, int userId, CancellationToken cancellationToken)
    {
        var file = scope.FileEvent;
        if (file == null || scope.ProductId is not > 0 || file.ProductId != scope.ProductId || userId <= 0)
            return false;
        if (file.EntityId is not > 0)
            return false; // no unbound private metadata
        using var serviceScope = scopes.CreateScope();
        var access = serviceScope.ServiceProvider.GetRequiredService<IWorkItemAccessService>();
        var entity = file.EntityId.Value;
        return file.Module?.Trim().ToLowerInvariant() switch
        {
            "chat" => await access.GetChatGroupProductIdAsync(entity, cancellationToken) == file.ProductId
                && await access.CanAccessChatGroupAsync(entity, userId, cancellationToken),
            "tasks" => await access.GetTaskProductIdAsync(entity, cancellationToken) == file.ProductId
                && await access.CanAccessTaskAsync(entity, userId, cancellationToken),
            "tickets" => await access.GetSupportTicketProductIdAsync(entity, cancellationToken) == file.ProductId
                && await access.CanAccessSupportTicketAsync(entity, userId, cancellationToken),
            _ => false
        };
    }

    public async Task<RealtimeGroupScope?> AuthorizeAsync(string group, int userId, CancellationToken cancellationToken)
    {
        if (userId <= 0)
            return null;
        if (group == "calls:availability")
            return new(null);
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        int? productId = null, chatId = null, accountId = null;
        if (group.StartsWith("product_", StringComparison.Ordinal) && int.TryParse(group[8..], out var product) && product > 0)
            productId = product;
        else if (group.StartsWith("group_", StringComparison.Ordinal) && int.TryParse(group[6..], out var chat) && chat > 0)
        {
            chatId = chat;
            productId = await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
                "SELECT g.ProductId FROM dbo.ChatGroups g INNER JOIN dbo.ChatGroupMembers gm ON gm.GroupId=g.Id AND gm.UserId=@UserId WHERE g.Id=@Chat AND g.IsActive=1",
                new { UserId = userId, Chat = chat }, cancellationToken: cancellationToken));
        }
        else if (group.StartsWith("calls:", StringComparison.Ordinal))
        {
            var parts = group.Split(':');
            if (parts.Length != 4 || !int.TryParse(parts[1], out var account) || !int.TryParse(parts[2], out product) || !int.TryParse(parts[3], out var targetUser) || targetUser != userId)
                return null;
            productId = product;
            accountId = account;
        }
        if (!productId.HasValue)
            return null;
        var allowed = await ProductMembershipAccess.HasAccessAsync(connection, productId.Value, userId,
            cancellationToken, accountId: accountId);
        return allowed ? new(productId, chatId) : null;
    }
}
