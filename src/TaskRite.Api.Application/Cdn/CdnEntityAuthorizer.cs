using TaskRite.Api.Application.Common.Interfaces;

namespace TaskRite.Api.Application.Cdn;

public enum EntityAuthorizationStatus
{
    Allowed,
    InvalidRequest,
    NotFound,
    Forbidden
}

/// <summary>
/// Decides whether a user may use files of the task, ticket or chat group they belong to. The record must exist,
/// belong to the product, and be visible to the user. General files belong to no record.
/// </summary>
public sealed class CdnEntityAuthorizer
{
    private readonly IWorkItemAccessService _workItemAccess;

    public CdnEntityAuthorizer(IWorkItemAccessService workItemAccess)
    {
        _workItemAccess = workItemAccess;
    }

    public async Task<EntityAuthorizationStatus> AuthorizeAsync(int userId, int productId, string? module, int? entityId, CancellationToken cancellationToken)
    {
        if (productId <= 0 || userId <= 0)
            return EntityAuthorizationStatus.InvalidRequest;

        var normalizedModule = (module ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedModule is "" or CdnModules.General)
            return entityId.HasValue ? EntityAuthorizationStatus.InvalidRequest : EntityAuthorizationStatus.Allowed;
        if (!CdnModules.IsCdnApiModule(normalizedModule) || entityId is not > 0)
            return EntityAuthorizationStatus.InvalidRequest;

        var actualProductId = await FindProductIdAsync(normalizedModule, entityId.Value, cancellationToken);
        if (!actualProductId.HasValue)
            return EntityAuthorizationStatus.NotFound;
        if (actualProductId.Value != productId)
            return EntityAuthorizationStatus.Forbidden;

        return await CanAccessAsync(normalizedModule, entityId.Value, userId, cancellationToken)
            ? EntityAuthorizationStatus.Allowed
            : EntityAuthorizationStatus.Forbidden;
    }

    private async Task<int?> FindProductIdAsync(string module, int entityId, CancellationToken cancellationToken) => module switch
    {
        CdnModules.Tasks => await _workItemAccess.GetTaskProductIdAsync(entityId, cancellationToken),
        CdnModules.Tickets => await _workItemAccess.GetSupportTicketProductIdAsync(entityId, cancellationToken),
        CdnModules.Chat => await _workItemAccess.GetChatGroupProductIdAsync(entityId, cancellationToken),
        _ => null
    };

    private async Task<bool> CanAccessAsync(string module, int entityId, int userId, CancellationToken cancellationToken) => module switch
    {
        CdnModules.Tasks => await _workItemAccess.CanAccessTaskAsync(entityId, userId, cancellationToken),
        CdnModules.Tickets => await _workItemAccess.CanAccessSupportTicketAsync(entityId, userId, cancellationToken),
        CdnModules.Chat => await _workItemAccess.CanAccessChatGroupAsync(entityId, userId, cancellationToken),
        _ => false
    };
}
