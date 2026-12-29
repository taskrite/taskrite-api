namespace TaskRite.Api.Application.Products;

public sealed record ProductRoleDefinition(
    int Id,
    string Key,
    string Name,
    string Description,
    bool CanManageMembers,
    bool CanAccessDeliveryControl,
    bool CanAccessBilling);

public static class ProductRoles
{
    public const int CtoId = 1;
    public const int ProductOwnerId = 2;
    public const int ProjectManagerId = 3;
    public const int BusinessAnalystId = 4;
    public const int SoftwareDeveloperId = 5;
    public const int FrontendDeveloperId = 6;
    public const int BackendDeveloperId = 7;
    public const int FullstackDeveloperId = 8;
    public const int QaEngineerId = 9;
    public const int UiUxDesignerId = 10;
    public const int DevOpsEngineerId = 11;
    public const int ScrumMasterId = 12;
    public const int MobileDeveloperId = 13;
    public const int DataScientistId = 14;
    public const int OtherId = 15;

    public const string Cto = "CTO";
    public const string ProductOwner = "Product Owner";
    public const string ProjectManager = "Project Manager";
    public const string BusinessAnalyst = "Business Analyst";
    public const string SoftwareDeveloper = "Software Developer";
    public const string FrontendDeveloper = "Frontend Developer";
    public const string BackendDeveloper = "Backend Developer";
    public const string FullstackDeveloper = "Fullstack Developer";
    public const string QaEngineer = "QA Engineer";
    public const string UiUxDesigner = "UI/UX Designer";
    public const string DevOpsEngineer = "DevOps Engineer";
    public const string ScrumMaster = "Scrum Master";
    public const string MobileDeveloper = "Mobile Developer";
    public const string DataScientist = "Data Scientist";
    public const string Other = "Other";

    public const string DefaultMemberRole = SoftwareDeveloper;
    public const int DefaultMemberRoleId = SoftwareDeveloperId;
    public const string InitialOwnerRole = Cto;
    public const int InitialOwnerRoleId = CtoId;

    private static readonly IReadOnlyDictionary<string, string> AliasMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["cto"] = Cto,
        ["chief technology officer"] = Cto,
        ["admin"] = Cto,
        ["owner"] = Cto,
        ["product owner"] = ProductOwner,
        ["product-owner"] = ProductOwner,
        ["product_owner"] = ProductOwner,
        ["po"] = ProductOwner,
        ["project manager"] = ProjectManager,
        ["product manager"] = ProjectManager,
        ["pm"] = ProjectManager,
        ["business analyst"] = BusinessAnalyst,
        ["ba"] = BusinessAnalyst,
        ["software developer"] = SoftwareDeveloper,
        ["developer"] = SoftwareDeveloper,
        ["member"] = SoftwareDeveloper,
        ["user"] = SoftwareDeveloper,
        ["frontend developer"] = FrontendDeveloper,
        ["front-end developer"] = FrontendDeveloper,
        ["backend developer"] = BackendDeveloper,
        ["back-end developer"] = BackendDeveloper,
        ["fullstack developer"] = FullstackDeveloper,
        ["full-stack developer"] = FullstackDeveloper,
        ["qa engineer"] = QaEngineer,
        ["quality assurance"] = QaEngineer,
        ["ui/ux designer"] = UiUxDesigner,
        ["ui ux designer"] = UiUxDesigner,
        ["designer"] = UiUxDesigner,
        ["devops engineer"] = DevOpsEngineer,
        ["devops"] = DevOpsEngineer,
        ["scrum master"] = ScrumMaster,
        ["mobile developer"] = MobileDeveloper,
        ["data scientist"] = DataScientist,
        ["other"] = Other
    };

    public static readonly IReadOnlyList<ProductRoleDefinition> All = new[]
    {
        new ProductRoleDefinition(CtoId, "cto", Cto, "Owns product-level technical governance and team administration.", true, true, true),
        new ProductRoleDefinition(ProductOwnerId, "product_owner", ProductOwner, "Owns product priorities, backlog and product team membership.", true, true, true),
        new ProductRoleDefinition(ProjectManagerId, "project_manager", ProjectManager, "Coordinates delivery, planning and member operations.", true, true, true),
        new ProductRoleDefinition(BusinessAnalystId, "business_analyst", BusinessAnalyst, "Tracks requirements, delivery risks and business flow.", false, true, false),
        new ProductRoleDefinition(SoftwareDeveloperId, "software_developer", SoftwareDeveloper, "Builds and maintains product functionality.", false, false, false),
        new ProductRoleDefinition(FrontendDeveloperId, "frontend_developer", FrontendDeveloper, "Builds user-facing product interfaces.", false, false, false),
        new ProductRoleDefinition(BackendDeveloperId, "backend_developer", BackendDeveloper, "Builds APIs, integrations and backend services.", false, false, false),
        new ProductRoleDefinition(FullstackDeveloperId, "fullstack_developer", FullstackDeveloper, "Works across frontend and backend delivery.", false, false, false),
        new ProductRoleDefinition(QaEngineerId, "qa_engineer", QaEngineer, "Owns product quality and release validation.", false, false, false),
        new ProductRoleDefinition(UiUxDesignerId, "ui_ux_designer", UiUxDesigner, "Designs product flows and visual experiences.", false, false, false),
        new ProductRoleDefinition(DevOpsEngineerId, "devops_engineer", DevOpsEngineer, "Owns deployment, environments and delivery infrastructure.", false, false, false),
        new ProductRoleDefinition(ScrumMasterId, "scrum_master", ScrumMaster, "Facilitates agile ceremonies and delivery health.", false, true, false),
        new ProductRoleDefinition(MobileDeveloperId, "mobile_developer", MobileDeveloper, "Builds mobile product experiences.", false, false, false),
        new ProductRoleDefinition(DataScientistId, "data_scientist", DataScientist, "Works on data, analytics and intelligence features.", false, false, false),
        new ProductRoleDefinition(OtherId, "other", Other, "Product member with a custom or uncategorized responsibility.", false, false, false)
    };

    public static IReadOnlyCollection<string> Names { get; } = All.Select(role => role.Name).ToArray();

    public static bool TryNormalize(string? role, out string normalized)
    {
        normalized = Normalize(role);
        var normalizedRole = normalized;
        return All.Any(definition => string.Equals(definition.Name, normalizedRole, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeOrDefault(string? role, string defaultRole = DefaultMemberRole)
    {
        return TryNormalize(role, out var normalized) ? normalized : defaultRole;
    }

    public static int GetIdOrDefault(string? role, int defaultRoleId = DefaultMemberRoleId)
    {
        return TryGetDefinition(role, out var definition) ? definition.Id : defaultRoleId;
    }

    public static string GetNameOrDefault(int? roleId, string defaultRole = DefaultMemberRole)
    {
        return All.FirstOrDefault(role => role.Id == roleId)?.Name ?? defaultRole;
    }

    public static bool IsKnown(string? role) => TryNormalize(role, out _);

    private static bool TryGetDefinition(string? role, out ProductRoleDefinition definition)
    {
        TryNormalize(role, out var normalized);
        var normalizedRole = normalized;
        definition = All.FirstOrDefault(item => string.Equals(item.Name, normalizedRole, StringComparison.OrdinalIgnoreCase))!;
        return definition is not null;
    }

    private static string Normalize(string? role)
    {
        var key = NormalizeKey(role);
        if (string.IsNullOrWhiteSpace(key))
            return string.Empty;
        return AliasMap.TryGetValue(key, out var normalized) ? normalized : role!.Trim();
    }

    private static string NormalizeKey(string? role)
    {
        return string.IsNullOrWhiteSpace(role)
            ? string.Empty
            : role.Trim().Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();
    }
}
