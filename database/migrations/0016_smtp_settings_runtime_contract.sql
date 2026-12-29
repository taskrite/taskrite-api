SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Smtp_Settings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Smtp_Settings
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Smtp_Settings PRIMARY KEY,
        Host NVARCHAR(255) NOT NULL,
        Port INT NOT NULL,
        Username NVARCHAR(255) NOT NULL,
        Password NVARCHAR(512) NOT NULL,
        Enable_Ssl BIT NOT NULL CONSTRAINT DF_Smtp_Settings_Enable_Ssl DEFAULT (1),
        From_Email NVARCHAR(255) NOT NULL,
        From_Name NVARCHAR(255) NOT NULL,
        Is_Active BIT NOT NULL CONSTRAINT DF_Smtp_Settings_Is_Active DEFAULT (1),
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Smtp_Settings_Is_Deleted DEFAULT (0),
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Smtp_Settings_Created_At DEFAULT SYSUTCDATETIME(),
        Updated_At DATETIME2(0) NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.Smtp_Settings', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Smtp_Settings', N'Created_At') IS NULL
BEGIN
    ALTER TABLE dbo.Smtp_Settings
        ADD Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Smtp_Settings_Created_At DEFAULT SYSUTCDATETIME();
END;
GO

IF OBJECT_ID(N'dbo.Smtp_Settings', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Smtp_Settings', N'Updated_At') IS NULL
BEGIN
    ALTER TABLE dbo.Smtp_Settings ADD Updated_At DATETIME2(0) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Smtp_Settings_Active'
      AND object_id = OBJECT_ID(N'dbo.Smtp_Settings')
)
BEGIN
    CREATE INDEX IX_Smtp_Settings_Active
        ON dbo.Smtp_Settings(Is_Deleted, Is_Active, ID DESC)
        INCLUDE (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name);
END;
GO
