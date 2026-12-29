using TaskRite.Api.Application.Products;
namespace TaskRite.Api.Application.ProductUserManagement;

public static class ProductRoleAssignmentPolicy
{
    private static int Level(string? role) => ProductRoles.NormalizeOrDefault(role, "") switch
    { ProductRoles.Cto => 0, ProductRoles.ProductOwner => 1, ProductRoles.ProjectManager => 2, _ => 3 };
    public static bool CanInvite(int actorId, int? targetId, string? actorRole, string? targetRole, string? requestedRole)
    {
        if (actorId <= 0 || targetId == actorId || !ProductRoles.IsKnown(requestedRole))
            return false;
        var actor = Level(actorRole);
        return actor < 3 && Level(requestedRole) >= actor && (targetRole == null || actor == 0 || Level(targetRole) > actor);
    }
    public static bool CanAssign(int actorId, int targetId, string? actorRole, string? targetRole, string? requestedRole)
    {
        if (actorId <= 0 || targetId <= 0 || actorId == targetId || !ProductRoles.IsKnown(requestedRole))
            return false;
        var actor = Level(actorRole);
        var current = Level(targetRole);
        var next = Level(requestedRole);
        return actor < 3 && next >= actor && (actor == 0 || current > actor);
    }
}
