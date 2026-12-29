IF COL_LENGTH(N'dbo.Support_Tickets', N'Completed_At') IS NULL
    ALTER TABLE dbo.Support_Tickets ADD Completed_At DATETIME2(0) NULL;
GO

IF OBJECT_ID(N'dbo.Support_Ticket_History', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Support_Ticket_History
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Support_Ticket_History PRIMARY KEY,
        Ticket_ID INT NOT NULL,
        Action_Type NVARCHAR(100) NOT NULL,
        Field_Changed NVARCHAR(100) NULL,
        Old_Value NVARCHAR(MAX) NULL,
        New_Value NVARCHAR(MAX) NULL,
        Actor_User_ID INT NULL,
        Actor_Name NVARCHAR(300) NULL,
        Actor_Department NVARCHAR(300) NULL,
        Notes NVARCHAR(MAX) NULL,
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Support_Ticket_History_Created_At DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_History', N'Actor_Name') IS NULL
    ALTER TABLE dbo.Support_Ticket_History ADD Actor_Name NVARCHAR(300) NULL;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_History', N'Actor_Department') IS NULL
    ALTER TABLE dbo.Support_Ticket_History ADD Actor_Department NVARCHAR(300) NULL;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_History', N'Notes') IS NULL
    ALTER TABLE dbo.Support_Ticket_History ADD Notes NVARCHAR(MAX) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Support_Ticket_History_Ticket_Created' AND object_id = OBJECT_ID(N'dbo.Support_Ticket_History'))
BEGIN
    CREATE INDEX IX_Support_Ticket_History_Ticket_Created
        ON dbo.Support_Ticket_History(Ticket_ID, Created_At, ID);
END;
GO

IF OBJECT_ID(N'dbo.Support_Ticket_Responses', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Support_Ticket_Responses
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Support_Ticket_Responses PRIMARY KEY,
        Ticket_ID INT NOT NULL,
        Content NVARCHAR(MAX) NOT NULL,
        Created_By INT NULL,
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Support_Ticket_Responses_Created_At DEFAULT SYSUTCDATETIME(),
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Support_Ticket_Responses_Is_Deleted DEFAULT (0)
    );
END;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_Responses', N'Created_By') IS NULL
    ALTER TABLE dbo.Support_Ticket_Responses ADD Created_By INT NULL;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_Responses', N'Is_Deleted') IS NULL
    ALTER TABLE dbo.Support_Ticket_Responses ADD Is_Deleted BIT NOT NULL CONSTRAINT DF_Support_Ticket_Responses_Is_Deleted DEFAULT (0);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Support_Ticket_Responses_Ticket_Active_Created' AND object_id = OBJECT_ID(N'dbo.Support_Ticket_Responses'))
BEGIN
    CREATE INDEX IX_Support_Ticket_Responses_Ticket_Active_Created
        ON dbo.Support_Ticket_Responses(Ticket_ID, Is_Deleted, Created_At, ID);
END;
GO

IF OBJECT_ID(N'dbo.Support_Ticket_Attachments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Support_Ticket_Attachments
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Support_Ticket_Attachments PRIMARY KEY,
        Ticket_ID INT NOT NULL,
        File_Name NVARCHAR(512) NOT NULL,
        File_Size NVARCHAR(64) NULL,
        File_Url NVARCHAR(1000) NULL,
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Support_Ticket_Attachments_Created_At DEFAULT SYSUTCDATETIME(),
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Support_Ticket_Attachments_Is_Deleted DEFAULT (0)
    );
END;
GO

IF COL_LENGTH(N'dbo.Support_Ticket_Attachments', N'Is_Deleted') IS NULL
    ALTER TABLE dbo.Support_Ticket_Attachments ADD Is_Deleted BIT NOT NULL CONSTRAINT DF_Support_Ticket_Attachments_Is_Deleted DEFAULT (0);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Support_Ticket_Attachments_Ticket_Active_Created' AND object_id = OBJECT_ID(N'dbo.Support_Ticket_Attachments'))
BEGIN
    CREATE INDEX IX_Support_Ticket_Attachments_Ticket_Active_Created
        ON dbo.Support_Ticket_Attachments(Ticket_ID, Is_Deleted, Created_At DESC);
END;
GO
