SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Principals', N'Is_Active') IS NULL
BEGIN
    ALTER TABLE dbo.Principals
        ADD Is_Active BIT NOT NULL CONSTRAINT DF_Principals_Is_Active DEFAULT (1);
END;
GO

IF COL_LENGTH(N'dbo.Principals', N'Insert_Datetime') IS NULL
BEGIN
    ALTER TABLE dbo.Principals
        ADD Insert_Datetime DATETIME2(0) NOT NULL CONSTRAINT DF_Principals_Insert_Datetime DEFAULT SYSUTCDATETIME();
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Principals_User_Active'
      AND object_id = OBJECT_ID(N'dbo.Principals')
)
BEGIN
    CREATE INDEX IX_Principals_User_Active
        ON dbo.Principals(User_ID, Is_Deleted, Is_Active)
        INCLUDE (Principal_Type, Display_Name);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Principals_Agent_Active'
      AND object_id = OBJECT_ID(N'dbo.Principals')
)
BEGIN
    CREATE INDEX IX_Principals_Agent_Active
        ON dbo.Principals(Agent_ID, Is_Deleted, Is_Active)
        INCLUDE (Principal_Type, Display_Name);
END;
GO
