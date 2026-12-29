SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.PluginInstallations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PluginInstallations
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PluginInstallations PRIMARY KEY,
        PluginKey NVARCHAR(120) NOT NULL,
        IsInstalled BIT NOT NULL CONSTRAINT DF_PluginInstallations_IsInstalled DEFAULT (0),
        InsertDateTime DATETIME2(0) NOT NULL CONSTRAINT DF_PluginInstallations_InsertDateTime DEFAULT SYSUTCDATETIME(),
        UpdateDateTime DATETIME2(0) NULL
    );
END;
GO

IF COL_LENGTH(N'dbo.PluginInstallations', N'UpdateDateTime') IS NULL
BEGIN
    ALTER TABLE dbo.PluginInstallations ADD UpdateDateTime DATETIME2(0) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'UX_PluginInstallations_PluginKey'
      AND object_id = OBJECT_ID(N'dbo.PluginInstallations')
)
BEGIN
    CREATE UNIQUE INDEX UX_PluginInstallations_PluginKey
        ON dbo.PluginInstallations(PluginKey);
END;
GO

