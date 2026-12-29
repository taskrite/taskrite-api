-- Department categories: the built-in ones (no product, Is_System = 1) and the ones a product adds for itself.
-- The table was created by hand before the migration catalog existed; an existing table and its rows are left
-- as they are. A new table is filled with the same categories the API offers when the table is missing.
-- Departments without a category keep Category_ID = NULL and are shown as 'General'.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Department_Categories', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Department_Categories(
        ID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Department_Categories PRIMARY KEY,
        Product_ID int NULL CONSTRAINT FK_Department_Categories_Product REFERENCES dbo.Products(ID),
        Code nvarchar(50) NOT NULL,
        Name nvarchar(100) NOT NULL,
        Description nvarchar(500) NULL,
        Dashboard_Template_Key nvarchar(100) NOT NULL CONSTRAINT DF_Department_Categories_Template DEFAULT(N'general'),
        Is_System bit NOT NULL CONSTRAINT DF_Department_Categories_Is_System DEFAULT(0),
        Is_Active bit NOT NULL CONSTRAINT DF_Department_Categories_Is_Active DEFAULT(1),
        Sort_Order int NOT NULL CONSTRAINT DF_Department_Categories_Sort_Order DEFAULT(100),
        Created_By int NULL,
        Updated_By int NULL,
        Created_At datetime2(0) NOT NULL CONSTRAINT DF_Department_Categories_Created_At DEFAULT(SYSUTCDATETIME()),
        Updated_At datetime2(0) NOT NULL CONSTRAINT DF_Department_Categories_Updated_At DEFAULT(SYSUTCDATETIME())
    );
    -- A code is unique within its product, so products never block each other's codes.
    CREATE UNIQUE INDEX UX_Department_Categories_Product_Code
        ON dbo.Department_Categories(Product_ID, Code) WHERE Product_ID IS NOT NULL;
    CREATE UNIQUE INDEX UX_Department_Categories_System_Code
        ON dbo.Department_Categories(Code) WHERE Product_ID IS NULL;

    INSERT dbo.Department_Categories(Code, Name, Description, Dashboard_Template_Key, Is_System, Sort_Order)
    VALUES
        (N'GENERAL', N'General', N'Safe default category for uncategorized departments.', N'general', 1, 10),
        (N'IT', N'Information Technology', N'IT support, systems, incidents, and service operations.', N'it', 1, 20),
        (N'SOFTWARE', N'Software Development', N'Software delivery, sprint execution, review, and release work.', N'software', 1, 30),
        (N'OPERATIONS', N'Operations', N'Operational execution, request queues, approvals, and SLA work.', N'operations', 1, 40),
        (N'SALES', N'Sales', N'Sales follow-up tasks, customer requests, and meeting-driven work.', N'sales', 1, 50),
        (N'MARKETING', N'Marketing', N'Marketing planning, campaigns, content, and cross-functional work.', N'marketing', 1, 60),
        (N'HR', N'Human Resources', N'HR tasks, onboarding workflows, employee requests, and approvals.', N'hr', 1, 70),
        (N'FINANCE', N'Finance', N'Finance work queues, approvals, due dates, and assigned work.', N'finance', 1, 80),
        (N'SUPPORT', N'Customer Support', N'Customer support requests, ticket queues, and SLA response work.', N'support', 1, 90),
        (N'PRODUCT', N'Product Management', N'Backlog, delivery health, prioritization, and planning work.', N'product', 1, 100),
        (N'BUSINESS_ANALYSIS', N'Business Analysis', N'Requirements, discovery, analysis, and delivery coordination.', N'business-analysis', 1, 110),
        (N'ADMINISTRATION', N'Administration', N'Administrative operations and organization coordination.', N'administration', 1, 120);
END
GO
IF COL_LENGTH(N'dbo.Departments', N'Category_ID') IS NULL
    ALTER TABLE dbo.Departments ADD Category_ID int NULL
        CONSTRAINT FK_Departments_Department_Categories REFERENCES dbo.Department_Categories(ID);
IF COL_LENGTH(N'dbo.Departments', N'Sort_Order') IS NULL
    ALTER TABLE dbo.Departments ADD Sort_Order int NOT NULL
        CONSTRAINT DF_Departments_Sort_Order DEFAULT(100) WITH VALUES;
GO
