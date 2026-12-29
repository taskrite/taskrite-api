SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Audit_Logs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Audit_Logs
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Audit_Logs PRIMARY KEY,
        ProductId INT NOT NULL,
        DepartmentId INT NULL,
        ActorUserId INT NOT NULL,
        ActorDisplayNameSnapshot NVARCHAR(240) NOT NULL CONSTRAINT DF_Audit_Logs_ActorDisplayNameSnapshot DEFAULT (N''),
        ActorUsernameSnapshot NVARCHAR(160) NOT NULL CONSTRAINT DF_Audit_Logs_ActorUsernameSnapshot DEFAULT (N''),
        ActorEmailSnapshot NVARCHAR(320) NULL,
        [Action] NVARCHAR(120) NOT NULL,
        EntityType NVARCHAR(120) NOT NULL,
        EntityId NVARCHAR(120) NULL,
        EntityDisplayName NVARCHAR(300) NULL,
        TargetUserId INT NULL,
        TargetDisplayNameSnapshot NVARCHAR(240) NULL,
        [Description] NVARCHAR(1000) NULL,
        OldValuesJson NVARCHAR(MAX) NULL,
        NewValuesJson NVARCHAR(MAX) NULL,
        ChangedFieldsJson NVARCHAR(MAX) NULL,
        MetadataJson NVARCHAR(MAX) NULL,
        IpAddress NVARCHAR(64) NULL,
        UserAgent NVARCHAR(512) NULL,
        CorrelationId NVARCHAR(100) NULL,
        RequestId NVARCHAR(100) NULL,
        [Source] NVARCHAR(80) NOT NULL CONSTRAINT DF_Audit_Logs_Source DEFAULT (N'Backend'),
        Severity NVARCHAR(40) NOT NULL CONSTRAINT DF_Audit_Logs_Severity DEFAULT (N'Info'),
        IsSuccess BIT NOT NULL CONSTRAINT DF_Audit_Logs_IsSuccess DEFAULT (1),
        FailureReason NVARCHAR(1000) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_Audit_Logs_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Audit_Logs_Product_CreatedAt'
      AND object_id = OBJECT_ID(N'dbo.Audit_Logs')
)
BEGIN
    CREATE INDEX IX_Audit_Logs_Product_CreatedAt
        ON dbo.Audit_Logs(ProductId, CreatedAt DESC, Id DESC);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Audit_Logs_Department_CreatedAt'
      AND object_id = OBJECT_ID(N'dbo.Audit_Logs')
)
BEGIN
    CREATE INDEX IX_Audit_Logs_Department_CreatedAt
        ON dbo.Audit_Logs(ProductId, DepartmentId, CreatedAt DESC, Id DESC);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Audit_Logs_Action_Severity'
      AND object_id = OBJECT_ID(N'dbo.Audit_Logs')
)
BEGIN
    CREATE INDEX IX_Audit_Logs_Action_Severity
        ON dbo.Audit_Logs(ProductId, [Action], Severity, CreatedAt DESC);
END;
GO
