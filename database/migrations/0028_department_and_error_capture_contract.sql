-- Add only missing fields used by the existing department repository and error store.
IF COL_LENGTH('dbo.Departments','Description') IS NULL
    ALTER TABLE dbo.Departments ADD Description NVARCHAR(MAX) NULL;
IF COL_LENGTH('dbo.Departments','Email') IS NULL
    ALTER TABLE dbo.Departments ADD Email NVARCHAR(320) NULL;
IF COL_LENGTH('dbo.Departments','Created_By') IS NULL
    ALTER TABLE dbo.Departments ADD Created_By INT NULL;
IF COL_LENGTH('dbo.Departments','Created_Date') IS NULL
    ALTER TABLE dbo.Departments ADD Created_Date DATETIME2 NULL;
IF COL_LENGTH('dbo.Departments','Updated_Date') IS NULL
    ALTER TABLE dbo.Departments ADD Updated_Date DATETIME2 NULL;
GO
IF OBJECT_ID('dbo.System_Admin_ErrorEvents','U') IS NULL
BEGIN
    CREATE TABLE dbo.System_Admin_ErrorEvents
    (
        Id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Area NVARCHAR(120) NULL,
        Endpoint NVARCHAR(256) NULL,
        Method NVARCHAR(16) NULL,
        StatusCode INT NULL,
        Message NVARCHAR(1024) NULL,
        TraceId NVARCHAR(128) NULL,
        CreatedAtUtc DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
