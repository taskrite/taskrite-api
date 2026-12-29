SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Login_OTP_Tokens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Login_OTP_Tokens
    (
        ID BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Login_OTP_Tokens PRIMARY KEY,
        User_ID INT NOT NULL,
        Code NVARCHAR(32) NOT NULL,
        Temp_Token NVARCHAR(256) NOT NULL,
        Expires_At DATETIME2(0) NOT NULL,
        Is_Used BIT NOT NULL CONSTRAINT DF_Login_OTP_Tokens_Is_Used DEFAULT (0),
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Login_OTP_Tokens_Created_At DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.Login_OTP_Tokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Login_OTP_Tokens', N'Created_At') IS NULL
BEGIN
    ALTER TABLE dbo.Login_OTP_Tokens
        ADD Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Login_OTP_Tokens_Created_At DEFAULT SYSUTCDATETIME();
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_Login_OTP_Tokens_Temp_Token_Active'
      AND object_id = OBJECT_ID(N'dbo.Login_OTP_Tokens')
)
BEGIN
    CREATE UNIQUE INDEX UX_Login_OTP_Tokens_Temp_Token_Active
        ON dbo.Login_OTP_Tokens(Temp_Token)
        WHERE Is_Used = 0;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Login_OTP_Tokens_User_Active'
      AND object_id = OBJECT_ID(N'dbo.Login_OTP_Tokens')
)
BEGIN
    CREATE INDEX IX_Login_OTP_Tokens_User_Active
        ON dbo.Login_OTP_Tokens(User_ID, Is_Used, Expires_At)
        INCLUDE (Temp_Token, Code);
END;
GO

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RefreshTokens
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_RefreshTokens PRIMARY KEY,
        UserId INT NOT NULL,
        Token NVARCHAR(512) NOT NULL,
        ExpiresAt DATETIME2(0) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_RefreshTokens_CreatedAt DEFAULT SYSUTCDATETIME(),
        CreatedByIp NVARCHAR(64) NULL,
        IsRevoked BIT NOT NULL CONSTRAINT DF_RefreshTokens_IsRevoked DEFAULT (0),
        RevokedAt DATETIME2(0) NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.RefreshTokens', N'CreatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.RefreshTokens
        ADD CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_RefreshTokens_CreatedAt DEFAULT SYSUTCDATETIME();
END;
GO

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.RefreshTokens', N'CreatedByIp') IS NULL
BEGIN
    ALTER TABLE dbo.RefreshTokens ADD CreatedByIp NVARCHAR(64) NULL;
END;
GO

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.RefreshTokens', N'IsRevoked') IS NULL
BEGIN
    ALTER TABLE dbo.RefreshTokens
        ADD IsRevoked BIT NOT NULL CONSTRAINT DF_RefreshTokens_IsRevoked DEFAULT (0);
END;
GO

IF OBJECT_ID(N'dbo.RefreshTokens', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.RefreshTokens', N'RevokedAt') IS NULL
BEGIN
    ALTER TABLE dbo.RefreshTokens ADD RevokedAt DATETIME2(0) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_RefreshTokens_Token'
      AND object_id = OBJECT_ID(N'dbo.RefreshTokens')
)
BEGIN
    CREATE UNIQUE INDEX UX_RefreshTokens_Token
        ON dbo.RefreshTokens(Token);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_RefreshTokens_User_Active'
      AND object_id = OBJECT_ID(N'dbo.RefreshTokens')
)
BEGIN
    CREATE INDEX IX_RefreshTokens_User_Active
        ON dbo.RefreshTokens(UserId, IsRevoked, ExpiresAt)
        INCLUDE (Token);
END;
GO
