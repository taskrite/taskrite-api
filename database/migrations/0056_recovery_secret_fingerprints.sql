-- Additive only. No legacy credential is copied, deleted or automatically accepted.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
IF OBJECT_ID(N'dbo.Password_Reset_Tokens',N'U') IS NULL
    THROW 51056,'Password reset runtime schema must precede recovery fingerprints.',1;
GO
IF COL_LENGTH(N'dbo.Password_Reset_Tokens',N'CodeFingerprint') IS NULL
    ALTER TABLE dbo.Password_Reset_Tokens ADD CodeFingerprint varchar(128) COLLATE Latin1_General_100_BIN2 NULL;
IF COL_LENGTH(N'dbo.Password_Reset_Tokens',N'ResetTokenFingerprint') IS NULL
    ALTER TABLE dbo.Password_Reset_Tokens ADD ResetTokenFingerprint varchar(128) COLLATE Latin1_General_100_BIN2 NULL;
GO
IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Password_Reset_Tokens')
    AND name IN(N'CodeFingerprint',N'ResetTokenFingerprint')
    AND (system_type_id<>167 OR user_type_id<>167 OR max_length<>128 OR is_nullable<>1 OR collation_name<>N'Latin1_General_100_BIN2' OR is_computed<>0))
    THROW 51056,'Incompatible recovery fingerprint columns.',1;
GO
-- Existing IX_Password_Reset_Tokens_User_Active supports the bounded user-scoped lookup.
-- Rollback: stop recovery writes; expire all outstanding challenges operationally; then drop these two columns.
-- An older application must never be rolled back while newly issued challenges remain valid.
