namespace TaskRite.Api.Application.Tasks.Models;

public sealed record TaskEffectivePermissionsDto(int ContractVersion, int TaskId, int ProductId, int UserId,
    bool CanRead, bool CanEditFields, bool CanAssignSprints, bool CanDelete, bool CanManageSprints);
/// <summary>Product-level task capabilities used to show or hide actions; every mutation still re-authorizes.</summary>
public sealed record ProductTaskEffectivePermissionsDto(int ContractVersion, int ProductId, int UserId, bool CanManageSprints, bool CanDeleteTasks = false);
