-- Named board and backlog filter sets. A view stores only the filter part of the page URL (whitelisted keys,
-- normalised by the API), so applying it is the same as opening a bookmarked link. Private to its owner unless
-- IsShared is set, in which case every member of the product sees it; only the owner can delete it.
-- Additive and idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.TaskSavedViews', N'U') IS NULL
    CREATE TABLE dbo.TaskSavedViews (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSavedViews PRIMARY KEY,
        ProductId int NOT NULL CONSTRAINT FK_TaskSavedViews_Product REFERENCES dbo.Products (ID),
        UserId int NOT NULL CONSTRAINT FK_TaskSavedViews_User REFERENCES dbo.Users (ID),
        Scope nvarchar(16) NOT NULL CONSTRAINT CK_TaskSavedViews_Scope CHECK (Scope IN (N'board', N'backlog')),
        Name nvarchar(80) NOT NULL,
        Query nvarchar(1000) NOT NULL CONSTRAINT DF_TaskSavedViews_Query DEFAULT (N''),
        IsShared bit NOT NULL CONSTRAINT DF_TaskSavedViews_IsShared DEFAULT (0),
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_TaskSavedViews_CreatedAt DEFAULT (SYSUTCDATETIME())
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TaskSavedViews_Product_Scope' AND object_id = OBJECT_ID(N'dbo.TaskSavedViews'))
    CREATE INDEX IX_TaskSavedViews_Product_Scope ON dbo.TaskSavedViews (ProductId, Scope, UserId);
GO
