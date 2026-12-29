SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Users', N'EmailVerificationToken') IS NULL
BEGIN
    ALTER TABLE dbo.Users ADD EmailVerificationToken NVARCHAR(256) NULL;
END;

IF COL_LENGTH(N'dbo.Users', N'EmailVerificationTokenExpiry') IS NULL
BEGIN
    ALTER TABLE dbo.Users ADD EmailVerificationTokenExpiry DATETIME2(0) NULL;
END;

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_Users_EmailVerificationToken'
      AND object_id = OBJECT_ID(N'dbo.Users')
)
BEGIN
    EXEC(N'CREATE INDEX IX_Users_EmailVerificationToken
        ON dbo.Users(EmailVerificationToken)
        WHERE EmailVerificationToken IS NOT NULL;');
END;

MERGE dbo.ProductRoles AS target
USING (VALUES
    (1, N'cto', N'CTO', N'Owns product-level technical governance and team administration.', 1, 1, 1, 10),
    (2, N'product_owner', N'Product Owner', N'Owns product priorities, backlog and product team membership.', 1, 1, 1, 20),
    (3, N'project_manager', N'Project Manager', N'Coordinates delivery, planning and member operations.', 1, 1, 1, 30),
    (4, N'business_analyst', N'Business Analyst', N'Tracks requirements, delivery risks and business flow.', 0, 1, 0, 40),
    (5, N'software_developer', N'Software Developer', N'Builds and maintains product functionality.', 0, 0, 0, 50),
    (6, N'frontend_developer', N'Frontend Developer', N'Builds user-facing product interfaces.', 0, 0, 0, 60),
    (7, N'backend_developer', N'Backend Developer', N'Builds APIs, integrations and backend services.', 0, 0, 0, 70),
    (8, N'fullstack_developer', N'Fullstack Developer', N'Works across frontend and backend delivery.', 0, 0, 0, 80),
    (9, N'qa_engineer', N'QA Engineer', N'Owns product quality and release validation.', 0, 0, 0, 90),
    (10, N'ui_ux_designer', N'UI/UX Designer', N'Designs product flows and visual experiences.', 0, 0, 0, 100),
    (11, N'devops_engineer', N'DevOps Engineer', N'Owns deployment, environments and delivery infrastructure.', 0, 0, 0, 110),
    (12, N'scrum_master', N'Scrum Master', N'Facilitates agile ceremonies and delivery health.', 0, 1, 0, 120),
    (13, N'mobile_developer', N'Mobile Developer', N'Builds mobile product experiences.', 0, 0, 0, 130),
    (14, N'data_scientist', N'Data Scientist', N'Works on data, analytics and intelligence features.', 0, 0, 0, 140),
    (15, N'other', N'Other', N'Product member with a custom or uncategorized responsibility.', 0, 0, 0, 150)
) AS source (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder)
ON target.Id = source.Id
WHEN MATCHED THEN
    UPDATE SET
        [Key] = source.[Key],
        [Name] = source.[Name],
        [Description] = source.[Description],
        CanManageMembers = source.CanManageMembers,
        CanAccessDeliveryControl = source.CanAccessDeliveryControl,
        CanAccessBilling = source.CanAccessBilling,
        SortOrder = source.SortOrder,
        IsActive = 1
WHEN NOT MATCHED THEN
    INSERT (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder, IsActive)
    VALUES (source.Id, source.[Key], source.[Name], source.[Description], source.CanManageMembers, source.CanAccessDeliveryControl, source.CanAccessBilling, source.SortOrder, 1);

COMMIT TRANSACTION;
