-- Expand only. No token values are read, rewritten or classified by this DDL.
IF OBJECT_ID(N'dbo.Product_Git_Integrations', N'U') IS NULL
    THROW 51000, 'GitLab integration table is required.', 1;
IF COL_LENGTH(N'dbo.Product_Git_Integrations', N'TokenProtectionVersion') IS NULL
    ALTER TABLE dbo.Product_Git_Integrations ADD TokenProtectionVersion tinyint NULL;
IF COL_LENGTH(N'dbo.Product_Git_Integrations', N'TokenRowVersion') IS NULL
    ALTER TABLE dbo.Product_Git_Integrations ADD TokenRowVersion rowversion;
-- NULL = unclassified pre-upgrade record; 3 = authenticated record-bound envelope.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_GitLab_TokenProtectionVersion')
    EXEC(N'ALTER TABLE dbo.Product_Git_Integrations ADD CONSTRAINT CK_GitLab_TokenProtectionVersion
          CHECK (TokenProtectionVersion IS NULL OR TokenProtectionVersion = 3)');
