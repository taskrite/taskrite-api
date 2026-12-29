-- Login codes are stored only as a keyed verifier, never as plain text.
-- The API refuses to issue a login code without these columns, so nobody can log in before this has run.
-- Codes issued earlier are erased and can no longer be used: a login in progress has to be started again.
-- An API version that still writes plain text codes stops working after this; stop it first.
-- A database that already has the verifier columns is left as it is.
-- Run only through DatabaseMigrator. There is no way back to plain text codes.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Login_OTP_Tokens', N'U') IS NULL
    THROW 51081, 'Login_OTP_Tokens is missing.', 1;
IF COL_LENGTH(N'dbo.Login_OTP_Tokens', N'CodeVerifier') IS NULL
BEGIN
    DECLARE @type sysname, @length smallint;
    SELECT @type = TYPE_NAME(system_type_id), @length = max_length
    FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Login_OTP_Tokens') AND name = N'Code';

    -- This index includes the plain text column and is replaced by UX_LoginOtp_OneActiveUser below.
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Login_OTP_Tokens') AND name = N'IX_Login_OTP_Tokens_User_Active')
        DROP INDEX IX_Login_OTP_Tokens_User_Active ON dbo.Login_OTP_Tokens;
    IF @type = N'varchar' AND @length = 6
        ALTER TABLE dbo.Login_OTP_Tokens ALTER COLUMN Code varchar(6) NULL;
    ELSE IF @type = N'nvarchar' AND @length = 64
        ALTER TABLE dbo.Login_OTP_Tokens ALTER COLUMN Code nvarchar(32) NULL;
    ELSE
        THROW 51081, 'Login_OTP_Tokens.Code has an unexpected type.', 1;

    UPDATE dbo.Login_OTP_Tokens WITH (TABLOCKX, HOLDLOCK) SET Is_Used = 1, Code = NULL;

    ALTER TABLE dbo.Login_OTP_Tokens ADD
        CodeVerifier binary(32) NULL,
        VerifierKeyId varchar(24) NULL,
        Purpose varchar(16) NULL,
        AuthSecurityVersion bigint NULL,
        FailedAttempts int NOT NULL CONSTRAINT DF_LoginOtp_FailedAttempts DEFAULT(0),
        MaxAttempts int NOT NULL CONSTRAINT DF_LoginOtp_MaxAttempts DEFAULT(5);

    -- EXEC, because this batch is compiled before the columns above exist.
    EXEC(N'ALTER TABLE dbo.Login_OTP_Tokens WITH CHECK ADD
        CONSTRAINT CK_LoginOtp_NoPlaintext CHECK(Code IS NULL),
        CONSTRAINT CK_LoginOtp_Verifier CHECK(
            FailedAttempts >= 0 AND MaxAttempts BETWEEN 1 AND 10 AND FailedAttempts <= MaxAttempts AND
            (Is_Used = 1 OR (CodeVerifier IS NOT NULL AND VerifierKeyId IS NOT NULL AND Purpose = ''login''
                AND AuthSecurityVersion IS NOT NULL AND AuthSecurityVersion >= 0 AND FailedAttempts < MaxAttempts)));');

    CREATE UNIQUE INDEX UX_LoginOtp_OneActiveUser ON dbo.Login_OTP_Tokens(User_ID) WHERE Is_Used = 0;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Login_OTP_Tokens') AND name = N'UX_Login_OTP_Tokens_Temp_Token_Active')
        CREATE UNIQUE INDEX UX_Login_OTP_Tokens_Temp_Token_Active ON dbo.Login_OTP_Tokens(Temp_Token) WHERE Is_Used = 0;
END
GO
