-- Existing GitLab service contract; never replace an installed integration table.
IF OBJECT_ID(N'dbo.Product_Git_Integrations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Product_Git_Integrations
    (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product_Git_Integrations PRIMARY KEY,
        ProductId int NOT NULL,
        Provider nvarchar(50) NOT NULL,
        BaseUrl nvarchar(2048) NOT NULL,
        ProjectName nvarchar(512) NULL,
        ProjectId nvarchar(512) NOT NULL,
        PersonalAccessToken nvarchar(max) NULL,
        DefaultBranch nvarchar(512) NULL,
        IsActive bit NOT NULL CONSTRAINT DF_Product_Git_Integrations_IsActive DEFAULT (1),
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_Product_Git_Integrations_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt datetime2 NULL
    );
    CREATE INDEX IX_Product_Git_Integrations_ProductProvider
        ON dbo.Product_Git_Integrations(ProductId, Provider);
END;
