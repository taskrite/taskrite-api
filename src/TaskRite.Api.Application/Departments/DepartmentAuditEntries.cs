using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Departments.Models;

namespace TaskRite.Api.Application.Departments;

/// <summary>Builds the audit records of departments and their members.</summary>
public static class DepartmentAuditEntries
{
    public static AuditLogEntryRequest Created(DepartmentCreatedResult department) => new()
    {
        ProductId = department.ProductId,
        DepartmentId = department.Id,
        Action = AuditActions.DepartmentCreated,
        EntityType = AuditEntityTypes.Department,
        EntityId = department.Id.ToString(),
        EntityDisplayName = department.Name,
        Description = "Department created.",
        NewValues = new Dictionary<string, object?>
        {
            ["name"] = department.Name,
            ["description"] = department.Description ?? "",
            ["email"] = department.Email,
            ["categoryId"] = department.CategoryId,
            ["memberCount"] = 0
        },
        ChangedFields = new[] { "name", "description", "email", "categoryId" },
        Metadata = new Dictionary<string, object?> { ["productId"] = department.ProductId },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest Deleted(DepartmentAuditSnapshot department) => new()
    {
        ProductId = department.ProductId,
        DepartmentId = department.Id,
        Action = AuditActions.DepartmentDeleted,
        EntityType = AuditEntityTypes.Department,
        EntityId = department.Id.ToString(),
        EntityDisplayName = department.Name,
        Description = "Department deleted.",
        OldValues = new Dictionary<string, object?>
        {
            ["name"] = department.Name,
            ["description"] = department.Description,
            ["email"] = department.Email,
            ["managerUserId"] = department.CreatedBy,
            ["managerDisplayName"] = department.ManagerDisplayName,
            ["memberCount"] = department.MemberCount,
            ["isDeleted"] = department.IsDeleted
        },
        ChangedFields = new[] { "isDeleted" },
        Metadata = new Dictionary<string, object?>
        {
            ["managerDisplayName"] = department.ManagerDisplayName,
            ["memberCount"] = department.MemberCount
        },
        Severity = AuditSeverities.Critical
    };

    /// <summary>
    /// One summary record, then one record each for a new name and a new description. Empty when nothing changed.
    /// </summary>
    public static IReadOnlyList<AuditLogEntryRequest> Updated(DepartmentAuditSnapshot before, DepartmentAuditSnapshot after)
    {
        var fields = new (string Name, string? Old, string? New)[]
        {
            ("name", before.Name, after.Name),
            ("description", before.Description, after.Description),
            ("email", before.Email, after.Email)
        };
        var changed = fields.Where(field => field.Old != field.New).ToList();
        if (changed.Count == 0)
            return Array.Empty<AuditLogEntryRequest>();

        var entries = new List<AuditLogEntryRequest> { Change(AuditActions.DepartmentUpdated, "Department updated.", changed) };
        foreach (var field in changed)
        {
            if (field.Name == "name")
                entries.Add(Change(AuditActions.DepartmentNameChanged, "Department name changed.", new[] { field }));
            else if (field.Name == "description")
                entries.Add(Change(AuditActions.DepartmentDescriptionChanged, "Department description changed.", new[] { field }));
        }
        return entries;

        AuditLogEntryRequest Change(string action, string description, IReadOnlyCollection<(string Name, string? Old, string? New)> changes) => new()
        {
            ProductId = after.ProductId,
            DepartmentId = after.Id,
            Action = action,
            EntityType = AuditEntityTypes.Department,
            EntityId = after.Id.ToString(),
            EntityDisplayName = after.Name,
            Description = description,
            OldValues = changes.ToDictionary(field => field.Name, field => (object?)field.Old),
            NewValues = changes.ToDictionary(field => field.Name, field => (object?)field.New),
            ChangedFields = changes.Select(field => field.Name).ToArray(),
            Severity = AuditSeverities.Info
        };
    }

    public static AuditLogEntryRequest MemberAdded(int productId, int departmentId, int userId, string role, bool reactivated, DepartmentAuditSnapshot? department, DepartmentMemberAuditSnapshot? member) => new()
    {
        ProductId = productId,
        DepartmentId = departmentId,
        Action = AuditActions.DepartmentMemberAdded,
        EntityType = AuditEntityTypes.DepartmentMember,
        EntityId = MemberEntityId(departmentId, userId),
        EntityDisplayName = department?.Name,
        TargetUserId = userId,
        TargetDisplayNameSnapshot = member?.DisplayName,
        Description = reactivated ? "Department member reactivated." : "Department member added.",
        NewValues = MembershipValues(departmentId, userId, department, member, member?.Role ?? role),
        ChangedFields = new[] { "membership" },
        Metadata = new Dictionary<string, object?> { ["reactivated"] = reactivated },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest MemberRemoved(int productId, int departmentId, int userId, DepartmentAuditSnapshot? department, DepartmentMemberAuditSnapshot? member) => new()
    {
        ProductId = productId,
        DepartmentId = departmentId,
        Action = AuditActions.DepartmentMemberRemoved,
        EntityType = AuditEntityTypes.DepartmentMember,
        EntityId = MemberEntityId(departmentId, userId),
        EntityDisplayName = department?.Name,
        TargetUserId = userId,
        TargetDisplayNameSnapshot = member?.DisplayName,
        Description = "Department member removed.",
        OldValues = MembershipValues(departmentId, userId, department, member, member?.Role),
        ChangedFields = new[] { "membership" },
        Metadata = new Dictionary<string, object?> { ["productId"] = productId },
        Severity = AuditSeverities.Warning
    };

    public static AuditLogEntryRequest MemberRoleChanged(int productId, int departmentId, int userId, string previousRole, string role, DepartmentAuditSnapshot? department, DepartmentMemberAuditSnapshot? member)
    {
        var becomesManager = role == DepartmentMemberRoles.Manager;
        return new AuditLogEntryRequest
        {
            ProductId = productId,
            DepartmentId = departmentId,
            Action = becomesManager ? AuditActions.DepartmentManagerAssigned : AuditActions.DepartmentManagerRemoved,
            EntityType = AuditEntityTypes.DepartmentMember,
            EntityId = MemberEntityId(departmentId, userId),
            EntityDisplayName = department?.Name,
            TargetUserId = userId,
            TargetDisplayNameSnapshot = member?.DisplayName,
            Description = becomesManager ? "Department manager assigned." : "Department manager removed.",
            OldValues = new Dictionary<string, object?> { ["role"] = previousRole },
            NewValues = new Dictionary<string, object?> { ["role"] = role },
            ChangedFields = new[] { "role" },
            Metadata = new Dictionary<string, object?> { ["productId"] = productId, ["departmentName"] = department?.Name }
        };
    }

    private static string MemberEntityId(int departmentId, int userId) => $"{departmentId}:{userId}";

    private static Dictionary<string, object?> MembershipValues(int departmentId, int userId, DepartmentAuditSnapshot? department, DepartmentMemberAuditSnapshot? member, string? role) => new()
    {
        ["departmentId"] = departmentId,
        ["departmentName"] = department?.Name,
        ["userId"] = userId,
        ["targetDisplayName"] = member?.DisplayName,
        ["role"] = role
    };
}
