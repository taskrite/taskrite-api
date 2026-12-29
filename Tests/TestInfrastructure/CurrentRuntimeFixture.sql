-- TEST FIXTURE ONLY. Matches recorded 2026-11-02 schema metadata and current
-- GitLab storage contract. Does not alter any migration file or history.
IF COL_LENGTH('dbo.Product_Git_Integrations','TokenProtectionVersion') IS NULL
 ALTER TABLE dbo.Product_Git_Integrations ADD TokenProtectionVersion tinyint NULL;
IF COL_LENGTH('dbo.Product_Git_Integrations','TokenRowVersion') IS NULL
 ALTER TABLE dbo.Product_Git_Integrations ADD TokenRowVersion rowversion NOT NULL;
GO
ALTER TABLE dbo.Product_Git_Integrations ALTER COLUMN PersonalAccessToken nvarchar(max) NULL;
ALTER TABLE dbo.Product_Git_Integrations WITH CHECK ADD CONSTRAINT CK_GitLab_TokenEncryptedOnly
CHECK (Provider <> 'gitlab' OR NULLIF(PersonalAccessToken, '') IS NULL
 OR (TokenProtectionVersion IS NOT NULL AND TokenProtectionVersion = 3
 AND PersonalAccessToken COLLATE Latin1_General_100_BIN2 LIKE N'enc:v3:%'));
-- No RefreshTokens policy/trigger/index or authentication mode is modified.
