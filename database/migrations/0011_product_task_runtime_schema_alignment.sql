SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Products', N'ProductImageUrl') IS NULL
BEGIN
    ALTER TABLE dbo.Products ADD ProductImageUrl NVARCHAR(1000) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Product_Users', N'Status') IS NULL
BEGIN
    ALTER TABLE dbo.Product_Users ADD [Status] INT NOT NULL CONSTRAINT DF_Product_Users_Status DEFAULT (1);
END;
GO

IF COL_LENGTH(N'dbo.Product_Users', N'Role') IS NULL
BEGIN
    ALTER TABLE dbo.Product_Users ADD [Role] NVARCHAR(64) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'CreatedBy') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD CreatedBy INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'UpdatedBy') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD UpdatedBy INT NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'CompletionAt') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD CompletionAt DATETIME2(0) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'DeletedAt') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD DeletedAt DATETIME2(0) NULL;
END;
GO

IF COL_LENGTH(N'dbo.Tasks', N'DeletedBy') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD DeletedBy INT NULL;
END;
GO

IF OBJECT_ID(N'dbo.Task_History', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Task_History
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Task_History PRIMARY KEY,
        Task_ID INT NOT NULL,
        Action_Type NVARCHAR(100) NOT NULL,
        Field_Changed NVARCHAR(100) NULL,
        Old_Value NVARCHAR(MAX) NULL,
        New_Value NVARCHAR(MAX) NULL,
        Actor_User_ID INT NULL,
        Actor_Name NVARCHAR(240) NULL,
        Actor_Department NVARCHAR(240) NULL,
        Notes NVARCHAR(MAX) NULL,
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Task_History_Created_At DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskNotes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskNotes
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskNotes PRIMARY KEY,
        TaskId INT NOT NULL,
        Note NVARCHAR(MAX) NOT NULL,
        CreatedBy INT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TaskNotes_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedBy INT NULL,
        UpdatedAt DATETIME2(0) NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_TaskNotes_IsDeleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskSubTasks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TaskSubTasks
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskSubTasks PRIMARY KEY,
        TaskId INT NOT NULL,
        Title NVARCHAR(300) NOT NULL,
        IsCompleted BIT NOT NULL CONSTRAINT DF_TaskSubTasks_IsCompleted DEFAULT (0),
        Assignee NVARCHAR(240) NULL,
        AssigneeId INT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_TaskSubTasks_CreatedAt DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(240) NULL,
        UpdatedAt DATETIME2(0) NULL,
        UpdatedBy NVARCHAR(240) NULL,
        CompletedAt DATETIME2(0) NULL,
        CompletedBy INT NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskSubTasks', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.TaskSubTasks', N'UpdatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSubTasks ADD UpdatedAt DATETIME2(0) NULL;
END;
GO

IF OBJECT_ID(N'dbo.TaskSubTasks', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.TaskSubTasks', N'UpdatedBy') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSubTasks ADD UpdatedBy NVARCHAR(240) NULL;
END;
GO

IF OBJECT_ID(N'dbo.TaskSubTasks', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.TaskSubTasks', N'CompletedBy') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSubTasks ADD CompletedBy INT NULL;
END;
GO

IF OBJECT_ID(N'dbo.User_Principals', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Principals
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_User_Principals PRIMARY KEY,
        User_ID INT NOT NULL,
        Principal_ID INT NOT NULL,
        Principal_Type NVARCHAR(40) NOT NULL,
        Is_Active BIT NOT NULL CONSTRAINT DF_User_Principals_Is_Active DEFAULT (1),
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_User_Principals_Created_At DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.TaskSprintAssignments', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.TaskSprintAssignments', N'AddedAt') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSprintAssignments ADD AddedAt DATETIME2(0) NULL;
END;
GO

IF OBJECT_ID(N'dbo.TaskSprintAssignments', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.TaskSprintAssignments', N'AddedBy') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSprintAssignments ADD AddedBy INT NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_Task_History_Task_Created'
      AND object_id = OBJECT_ID(N'dbo.Task_History')
)
BEGIN
    CREATE INDEX IX_Task_History_Task_Created
        ON dbo.Task_History(Task_ID, Created_At DESC);
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_TaskNotes_Task'
      AND object_id = OBJECT_ID(N'dbo.TaskNotes')
)
BEGIN
    CREATE INDEX IX_TaskNotes_Task
        ON dbo.TaskNotes(TaskId, IsDeleted, Id DESC);
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_TaskSubTasks_Task'
      AND object_id = OBJECT_ID(N'dbo.TaskSubTasks')
)
BEGIN
    CREATE INDEX IX_TaskSubTasks_Task
        ON dbo.TaskSubTasks(TaskId);
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'UX_User_Principals_User_Principal'
      AND object_id = OBJECT_ID(N'dbo.User_Principals')
)
BEGIN
    CREATE UNIQUE INDEX UX_User_Principals_User_Principal
        ON dbo.User_Principals(User_ID, Principal_ID, Principal_Type);
END;
GO


