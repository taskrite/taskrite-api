using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

/// <summary>Builds the audit records of products, their members and their invitations.</summary>
public static class ProductAuditEntries
{
    public static AuditLogEntryRequest ProductCreated(int productId, string productName, ProductCreateDto dto, int managerUserId) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductCreated,
        EntityType = AuditEntityTypes.Product,
        EntityId = productId.ToString(),
        EntityDisplayName = productName,
        Description = $"Product '{productName}' created.",
        NewValues = new Dictionary<string, object?>
        {
            ["name"] = dto.name,
            ["description"] = dto.description,
            ["managerUserId"] = managerUserId,
            ["status"] = dto.status,
            ["productImageUrl"] = LogoRevision(dto.productImageUrl)
        },
        ChangedFields = new[] { "name", "description", "managerUserId", "status", "productImageUrl" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest ProductDeleted(ProductAuditSnapshot product) => new()
    {
        ProductId = product.Id,
        Action = AuditActions.ProductDeleted,
        EntityType = AuditEntityTypes.Product,
        EntityId = product.Id.ToString(),
        EntityDisplayName = product.Name,
        Description = $"Product '{product.Name}' deleted.",
        OldValues = new Dictionary<string, object?>
        {
            ["name"] = product.Name,
            ["description"] = product.Description,
            ["managerUserId"] = product.ManagerUserId,
            ["status"] = product.Status,
            ["productImageUrl"] = LogoRevision(product.ProductImageUrl)
        },
        ChangedFields = new[] { "deleted" },
        Severity = AuditSeverities.Critical
    };

    /// <summary>The summary record of an update, or null when no field changed.</summary>
    public static AuditLogEntryRequest? ProductUpdated(ProductAuditSnapshot before, ProductAuditSnapshot after)
    {
        var fields = new (string Name, object? Old, object? New)[]
        {
            ("name", before.Name, after.Name),
            ("description", before.Description, after.Description),
            ("managerUserId", before.ManagerUserId, after.ManagerUserId),
            ("status", before.Status, after.Status),
            ("productImageUrl", LogoRevision(before.ProductImageUrl), LogoRevision(after.ProductImageUrl))
        };
        var changed = fields.Where(field => !Equals(field.Old, field.New)).ToList();
        if (changed.Count == 0)
            return null;

        return new AuditLogEntryRequest
        {
            ProductId = after.Id,
            Action = AuditActions.ProductUpdated,
            EntityType = AuditEntityTypes.Product,
            EntityId = after.Id.ToString(),
            EntityDisplayName = after.Name,
            Description = $"Product '{after.Name}' updated.",
            OldValues = changed.ToDictionary(field => field.Name, field => field.Old),
            NewValues = changed.ToDictionary(field => field.Name, field => field.New),
            ChangedFields = changed.Select(field => field.Name).ToList(),
            Severity = before.ManagerUserId != after.ManagerUserId ? AuditSeverities.Warning : AuditSeverities.Info
        };
    }

    public static AuditLogEntryRequest NameChanged(ProductAuditSnapshot before, ProductAuditSnapshot after)
        => SingleField(after, AuditActions.ProductNameChanged, "Product name changed.", "name", before.Name, after.Name, AuditSeverities.Info);

    public static AuditLogEntryRequest DescriptionChanged(ProductAuditSnapshot before, ProductAuditSnapshot after)
        => SingleField(after, AuditActions.ProductDescriptionChanged, "Product description changed.", "description", before.Description, after.Description, AuditSeverities.Info);

    public static AuditLogEntryRequest StatusChanged(ProductAuditSnapshot before, ProductAuditSnapshot after)
        => SingleField(
            after,
            after.Status ? AuditActions.ProductActivated : AuditActions.ProductDeactivated,
            after.Status ? "Product activated." : "Product deactivated.",
            "status", before.Status, after.Status, AuditSeverities.Warning);

    public static AuditLogEntryRequest ManagerChanged(ProductAuditSnapshot before, ProductAuditSnapshot after, string? previousManagerName, string? managerName) => new()
    {
        ProductId = after.Id,
        Action = AuditActions.ProductResponsibleManagerChanged,
        EntityType = AuditEntityTypes.Product,
        EntityId = after.Id.ToString(),
        EntityDisplayName = after.Name,
        TargetUserId = after.ManagerUserId,
        TargetDisplayNameSnapshot = managerName,
        Description = "Responsible manager changed.",
        OldValues = new Dictionary<string, object?> { ["managerUserId"] = before.ManagerUserId, ["managerName"] = previousManagerName },
        NewValues = new Dictionary<string, object?> { ["managerUserId"] = after.ManagerUserId, ["managerName"] = managerName },
        ChangedFields = new[] { "managerUserId" },
        Severity = AuditSeverities.Warning
    };

    public static AuditLogEntryRequest InitialOwnerAdded(int productId, string productName, int userId, string? displayName) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductMemberAdded,
        EntityType = AuditEntityTypes.ProductMember,
        EntityId = userId.ToString(),
        EntityDisplayName = productName,
        TargetUserId = userId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Initial product owner added as CTO.",
        NewValues = new Dictionary<string, object?> { ["role"] = ProductRoles.InitialOwnerRole },
        ChangedFields = new[] { "role" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest InvitedMemberAdded(int productId, int userId, string? displayName, string role) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductMemberAdded,
        EntityType = AuditEntityTypes.ProductMember,
        EntityId = userId.ToString(),
        TargetUserId = userId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Member added after accepting invitation.",
        NewValues = new Dictionary<string, object?> { ["role"] = role },
        ChangedFields = new[] { "role" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest MemberRemoved(int productId, int userId, string? displayName) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductMemberRemoved,
        EntityType = AuditEntityTypes.ProductMember,
        EntityId = userId.ToString(),
        TargetUserId = userId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Product member removed.",
        OldValues = new Dictionary<string, object?> { ["isDeleted"] = false },
        NewValues = new Dictionary<string, object?> { ["isDeleted"] = true },
        ChangedFields = new[] { "isDeleted" },
        Severity = AuditSeverities.Warning
    };

    public static AuditLogEntryRequest MemberInvited(int productId, string productName, int invitationId, string email, string role, int? invitedUserId, string? displayName) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductMemberInvited,
        EntityType = AuditEntityTypes.ProductInvitation,
        EntityId = invitationId.ToString(),
        EntityDisplayName = productName,
        TargetUserId = invitedUserId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Product invitation saved; delivery status tracked separately.",
        NewValues = new Dictionary<string, object?> { ["email"] = email, ["role"] = role },
        ChangedFields = new[] { "invitation" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest InvitationAccepted(int productId, int invitationId, int userId, string? displayName, string role) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductInvitationAccepted,
        EntityType = AuditEntityTypes.ProductInvitation,
        EntityId = invitationId.ToString(),
        TargetUserId = userId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Product invitation accepted.",
        NewValues = new Dictionary<string, object?> { ["status"] = "accepted", ["role"] = role },
        ChangedFields = new[] { "status" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest InvitationDeclined(int productId, int invitationId, int userId, string? displayName) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductInvitationDeclined,
        EntityType = AuditEntityTypes.ProductInvitation,
        EntityId = invitationId.ToString(),
        TargetUserId = userId,
        TargetDisplayNameSnapshot = displayName,
        Description = "Product invitation declined.",
        NewValues = new Dictionary<string, object?> { ["status"] = "declined" },
        ChangedFields = new[] { "status" },
        Severity = AuditSeverities.Info
    };

    public static AuditLogEntryRequest InvitationCancelled(int productId, int invitationId) => new()
    {
        ProductId = productId,
        Action = AuditActions.ProductInvitationCancelled,
        EntityType = AuditEntityTypes.ProductInvitation,
        EntityId = invitationId.ToString(),
        Description = "Product invitation cancelled.",
        NewValues = new Dictionary<string, object?> { ["status"] = "cancelled" },
        ChangedFields = new[] { "status" },
        Severity = AuditSeverities.Warning
    };

    private static AuditLogEntryRequest SingleField(ProductAuditSnapshot product, string action, string description, string field, object? oldValue, object? newValue, string severity) => new()
    {
        ProductId = product.Id,
        Action = action,
        EntityType = AuditEntityTypes.Product,
        EntityId = product.Id.ToString(),
        EntityDisplayName = product.Name,
        Description = description,
        OldValues = new Dictionary<string, object?> { [field] = oldValue },
        NewValues = new Dictionary<string, object?> { [field] = newValue },
        ChangedFields = new[] { field },
        Severity = severity
    };

    /// <summary>Logos are private images, so the audit log stores only a revision hash.</summary>
    private static string? LogoRevision(string? value) => string.IsNullOrEmpty(value) ? null : PrivateImageData.Revision(value);
}
