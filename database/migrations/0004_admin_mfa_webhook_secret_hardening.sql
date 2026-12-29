SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.System_Admin_Users', N'MfaEnabled') IS NULL
BEGIN
    ALTER TABLE dbo.System_Admin_Users
        ADD MfaEnabled bit NOT NULL
            CONSTRAINT DF_System_Admin_Users_MfaEnabled DEFAULT (0);
END;

IF COL_LENGTH(N'dbo.System_Admin_Users', N'MfaSecretProtected') IS NULL
BEGIN
    ALTER TABLE dbo.System_Admin_Users
        ADD MfaSecretProtected nvarchar(1000) NULL;
END;

IF COL_LENGTH(N'dbo.System_Admin_Users', N'MfaUpdatedAtUtc') IS NULL
BEGIN
    ALTER TABLE dbo.System_Admin_Users
        ADD MfaUpdatedAtUtc datetime2(0) NULL;
END;

IF COL_LENGTH(N'dbo.System_Admin_Users', N'MfaRecoveryNote') IS NULL
BEGIN
    ALTER TABLE dbo.System_Admin_Users
        ADD MfaRecoveryNote nvarchar(400) NULL;
END;

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_System_Admin_RefreshTokens_AdminUserId_IsRevoked'
      AND object_id = OBJECT_ID(N'dbo.System_Admin_RefreshTokens', N'U')
)
BEGIN
    CREATE INDEX IX_System_Admin_RefreshTokens_AdminUserId_IsRevoked
        ON dbo.System_Admin_RefreshTokens(AdminUserId, IsRevoked)
        INCLUDE (ExpiresAtUtc);
END;

COMMIT TRANSACTION;
