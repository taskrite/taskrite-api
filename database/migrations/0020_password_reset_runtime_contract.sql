SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Password_Reset_Tokens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Password_Reset_Tokens
    (
        ID BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Password_Reset_Tokens PRIMARY KEY,
        User_ID INT NOT NULL,
        Email NVARCHAR(320) NOT NULL,
        Code NVARCHAR(32) NOT NULL,
        Expires_At DATETIME2(0) NOT NULL,
        Is_Code_Used BIT NOT NULL CONSTRAINT DF_Password_Reset_Tokens_Is_Code_Used DEFAULT (0),
        Reset_Token NVARCHAR(256) NULL,
        Is_Reset_Used BIT NOT NULL CONSTRAINT DF_Password_Reset_Tokens_Is_Reset_Used DEFAULT (0),
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Password_Reset_Tokens_Created_At DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.Password_Reset_Tokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Password_Reset_Tokens', N'Created_At') IS NULL
BEGIN
    ALTER TABLE dbo.Password_Reset_Tokens
        ADD Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Password_Reset_Tokens_Created_At DEFAULT SYSUTCDATETIME();
END;
GO

IF OBJECT_ID(N'dbo.Password_Reset_Tokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Password_Reset_Tokens', N'Is_Reset_Used') IS NULL
BEGIN
    ALTER TABLE dbo.Password_Reset_Tokens
        ADD Is_Reset_Used BIT NOT NULL CONSTRAINT DF_Password_Reset_Tokens_Is_Reset_Used DEFAULT (0);
END;
GO

IF OBJECT_ID(N'dbo.Password_Reset_Tokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Password_Reset_Tokens', N'Reset_Token') IS NULL
BEGIN
    ALTER TABLE dbo.Password_Reset_Tokens ADD Reset_Token NVARCHAR(256) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Password_Reset_Tokens_Email_Code_Active'
      AND object_id = OBJECT_ID(N'dbo.Password_Reset_Tokens')
)
BEGIN
    CREATE INDEX IX_Password_Reset_Tokens_Email_Code_Active
        ON dbo.Password_Reset_Tokens(Email, Code, Is_Code_Used, Expires_At)
        INCLUDE (User_ID);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Password_Reset_Tokens_Email_Reset_Active'
      AND object_id = OBJECT_ID(N'dbo.Password_Reset_Tokens')
)
BEGIN
    CREATE INDEX IX_Password_Reset_Tokens_Email_Reset_Active
        ON dbo.Password_Reset_Tokens(Email, Reset_Token, Is_Reset_Used, Expires_At)
        INCLUDE (User_ID)
        WHERE Reset_Token IS NOT NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Password_Reset_Tokens_User_Active'
      AND object_id = OBJECT_ID(N'dbo.Password_Reset_Tokens')
)
BEGIN
    CREATE INDEX IX_Password_Reset_Tokens_User_Active
        ON dbo.Password_Reset_Tokens(User_ID, Is_Code_Used, Is_Reset_Used, Expires_At);
END;
GO
