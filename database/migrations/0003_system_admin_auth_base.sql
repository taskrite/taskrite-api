SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.System_Admin_Users', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.System_Admin_Users
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_System_Admin_Users PRIMARY KEY,
        Username NVARCHAR(100) NOT NULL,
        Email NVARCHAR(256) NOT NULL,
        DisplayName NVARCHAR(200) NOT NULL,
        PasswordHash NVARCHAR(500) NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_System_Admin_Users_IsActive DEFAULT (1),
        RequirePasswordChange BIT NOT NULL CONSTRAINT DF_System_Admin_Users_RequirePasswordChange DEFAULT (0),
        LastLoginAtUtc DATETIME2(0) NULL,
        LastLoginIp NVARCHAR(64) NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_System_Admin_Users_IsDeleted DEFAULT (0),
        CreatedAtUtc DATETIME2(0) NOT NULL CONSTRAINT DF_System_Admin_Users_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2(0) NULL,
        DeletedAtUtc DATETIME2(0) NULL
    );

    CREATE UNIQUE INDEX UX_System_Admin_Users_Username
        ON dbo.System_Admin_Users(Username)
        WHERE IsDeleted = 0;

    CREATE UNIQUE INDEX UX_System_Admin_Users_Email
        ON dbo.System_Admin_Users(Email)
        WHERE IsDeleted = 0;
END;

IF OBJECT_ID(N'dbo.System_Admin_RefreshTokens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.System_Admin_RefreshTokens
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_System_Admin_RefreshTokens PRIMARY KEY,
        AdminUserId INT NOT NULL,
        TokenHash NVARCHAR(256) NOT NULL,
        ExpiresAtUtc DATETIME2(0) NOT NULL,
        CreatedAtUtc DATETIME2(0) NOT NULL CONSTRAINT DF_System_Admin_RefreshTokens_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
        CreatedByIp NVARCHAR(64) NULL,
        IsRevoked BIT NOT NULL CONSTRAINT DF_System_Admin_RefreshTokens_IsRevoked DEFAULT (0),
        RevokedAtUtc DATETIME2(0) NULL,
        ReplacedByTokenHash NVARCHAR(256) NULL,
        CONSTRAINT FK_System_Admin_RefreshTokens_AdminUser
            FOREIGN KEY (AdminUserId) REFERENCES dbo.System_Admin_Users(Id)
    );

    CREATE UNIQUE INDEX UX_System_Admin_RefreshTokens_TokenHash
        ON dbo.System_Admin_RefreshTokens(TokenHash);
END;

COMMIT TRANSACTION;
