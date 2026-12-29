SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Agents', N'Is_Delete') IS NULL
BEGIN
    ALTER TABLE dbo.Agents ADD Is_Delete BIT NOT NULL CONSTRAINT DF_Agents_Is_Delete DEFAULT (0);
END;
GO

IF EXISTS (
    SELECT 1
    FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.Agents')
      AND name = N'Is_Deleted'
)
BEGIN
    EXEC(N'UPDATE dbo.Agents SET Is_Delete = Is_Deleted WHERE Is_Delete <> Is_Deleted;');
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Agents_Assignable'
      AND object_id = OBJECT_ID(N'dbo.Agents')
)
BEGIN
    CREATE INDEX IX_Agents_Assignable
        ON dbo.Agents(Is_Delete, Is_Active, Name, ID);
END;
GO
