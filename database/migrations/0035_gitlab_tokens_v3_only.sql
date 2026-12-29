-- Strict v3-only storage; no legacy backfill. Refuse unexpected old credentials without modifying them.
-- This does not decrypt tokens; the application's authenticated --verify is a separate prerequisite.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF EXISTS (
    SELECT 1 FROM dbo.Product_Git_Integrations WITH (UPDLOCK, HOLDLOCK)
    WHERE Provider = 'gitlab' AND NULLIF(PersonalAccessToken, '') IS NOT NULL
      AND (TokenProtectionVersion IS NULL OR TokenProtectionVersion <> 3
           OR PersonalAccessToken COLLATE Latin1_General_100_BIN2 NOT LIKE N'enc:v3:%')
)
    THROW 51000, 'GitLab token backfill is incomplete. Contract refused.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_GitLab_TokenEncryptedOnly')
    EXEC(N'ALTER TABLE dbo.Product_Git_Integrations WITH CHECK ADD CONSTRAINT CK_GitLab_TokenEncryptedOnly
        CHECK (Provider <> ''gitlab'' OR NULLIF(PersonalAccessToken, '''') IS NULL
        OR (TokenProtectionVersion IS NOT NULL AND TokenProtectionVersion = 3
            AND PersonalAccessToken COLLATE Latin1_General_100_BIN2 LIKE N''enc:v3:%''))');
COMMIT;

