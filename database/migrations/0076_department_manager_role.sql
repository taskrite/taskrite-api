-- Department managers.
-- Department_Users.Role (added in 0053) becomes the department's member role: 'member' or 'manager'.
-- A department manager sees the department's activity and weekly team statistics on the dashboard;
-- product owners and managers set the role from the department page.
-- Existing spellings ('Member', 'Manager', NULL) are normalized; other legacy values are kept as they are
-- and read as 'member'. Additive and idempotent.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.Department_Users', N'Role') IS NULL
    ALTER TABLE dbo.Department_Users ADD Role nvarchar(50) NULL;
GO

UPDATE dbo.Department_Users SET Role = N'manager'
WHERE LOWER(LTRIM(RTRIM(Role))) = N'manager' AND Role <> N'manager' COLLATE Latin1_General_CS_AS;
UPDATE dbo.Department_Users SET Role = N'member'
WHERE Role IS NULL OR LTRIM(RTRIM(Role)) = N'' OR (LOWER(LTRIM(RTRIM(Role))) = N'member' AND Role <> N'member' COLLATE Latin1_General_CS_AS);
GO

IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.Department_Users')
               AND parent_column_id = COLUMNPROPERTY(OBJECT_ID(N'dbo.Department_Users'), N'Role', 'ColumnId'))
    ALTER TABLE dbo.Department_Users ADD CONSTRAINT DF_Department_Users_Role DEFAULT (N'member') FOR Role;
GO

-- Dashboard and access checks look up the departments a user manages.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Department_Users') AND name = N'IX_Department_Users_Managers')
    CREATE NONCLUSTERED INDEX IX_Department_Users_Managers ON dbo.Department_Users (User_ID, Department_ID)
    WHERE Role = N'manager' AND Is_Deleted = 0;
GO
