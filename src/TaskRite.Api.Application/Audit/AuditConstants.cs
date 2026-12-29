namespace TaskRite.Api.Application.Audit;

public static class AuditActions
{
    public const string ProductCreated = nameof(ProductCreated);
    public const string ProductUpdated = nameof(ProductUpdated);
    public const string ProductNameChanged = nameof(ProductNameChanged);
    public const string ProductDescriptionChanged = nameof(ProductDescriptionChanged);
    public const string ProductResponsibleManagerChanged = nameof(ProductResponsibleManagerChanged);
    public const string ProductActivated = nameof(ProductActivated);
    public const string ProductDeactivated = nameof(ProductDeactivated);
    public const string ProductDeleted = nameof(ProductDeleted);
    public const string ProductMemberInvited = nameof(ProductMemberInvited);
    public const string ProductInvitationAccepted = nameof(ProductInvitationAccepted);
    public const string ProductInvitationDeclined = nameof(ProductInvitationDeclined);
    public const string ProductInvitationCancelled = nameof(ProductInvitationCancelled);
    public const string ProductMemberAdded = nameof(ProductMemberAdded);
    public const string ProductMemberRemoved = nameof(ProductMemberRemoved);
    public const string ProductMemberRoleChanged = nameof(ProductMemberRoleChanged);
    public const string ProductRoleAssigned = nameof(ProductRoleAssigned);
    public const string GitLabConnectionCreated = nameof(GitLabConnectionCreated);
    public const string GitLabConnectionUpdated = nameof(GitLabConnectionUpdated);
    public const string GitLabConnectionEnabled = nameof(GitLabConnectionEnabled);
    public const string GitLabConnectionDisabled = nameof(GitLabConnectionDisabled);
    public const string GitLabConnectionRemoved = nameof(GitLabConnectionRemoved);
    public const string GitLabDefaultBranchChanged = nameof(GitLabDefaultBranchChanged);
    public const string GitLabProjectChanged = nameof(GitLabProjectChanged);
    public const string GitLabTokenReplaced = nameof(GitLabTokenReplaced);
    public const string DepartmentCreated = nameof(DepartmentCreated);
    public const string DepartmentUpdated = nameof(DepartmentUpdated);
    public const string DepartmentNameChanged = nameof(DepartmentNameChanged);
    public const string DepartmentDescriptionChanged = nameof(DepartmentDescriptionChanged);
    public const string DepartmentDeleted = nameof(DepartmentDeleted);
    public const string DepartmentMemberAdded = nameof(DepartmentMemberAdded);
    public const string DepartmentMembersBulkAdded = nameof(DepartmentMembersBulkAdded);
    public const string DepartmentMemberRemoved = nameof(DepartmentMemberRemoved);
    public const string DepartmentMemberMoved = nameof(DepartmentMemberMoved);
    public const string DepartmentManagerAssigned = nameof(DepartmentManagerAssigned);
    public const string DepartmentManagerChanged = nameof(DepartmentManagerChanged);
    public const string DepartmentManagerRemoved = nameof(DepartmentManagerRemoved);
    public const string DepartmentParentChanged = nameof(DepartmentParentChanged);
    public const string DepartmentProductChanged = nameof(DepartmentProductChanged);
    public const string DepartmentRequestRoutingChanged = nameof(DepartmentRequestRoutingChanged);
    public const string DepartmentDefaultDestinationChanged = nameof(DepartmentDefaultDestinationChanged);
    public const string DepartmentEscalationChanged = nameof(DepartmentEscalationChanged);
    public const string DepartmentSlaProfileChanged = nameof(DepartmentSlaProfileChanged);
    public const string DepartmentPermissionChanged = nameof(DepartmentPermissionChanged);
    public const string DepartmentAdminAssigned = nameof(DepartmentAdminAssigned);
    public const string DepartmentAdminRemoved = nameof(DepartmentAdminRemoved);
    public const string SensitiveDepartmentSettingChanged = nameof(SensitiveDepartmentSettingChanged);
}

public static class AuditEntityTypes
{
    public const string Product = nameof(Product);
    public const string ProductMember = nameof(ProductMember);
    public const string ProductInvitation = nameof(ProductInvitation);
    public const string GitLabConnection = nameof(GitLabConnection);
    public const string ProductPermission = nameof(ProductPermission);
    public const string Department = nameof(Department);
    public const string DepartmentMember = nameof(DepartmentMember);
    public const string DepartmentManager = nameof(DepartmentManager);
    public const string DepartmentServiceFlow = nameof(DepartmentServiceFlow);
    public const string DepartmentPermission = nameof(DepartmentPermission);
}

public static class AuditSeverities
{
    public const string Info = nameof(Info);
    public const string Warning = nameof(Warning);
    public const string Critical = nameof(Critical);
}


