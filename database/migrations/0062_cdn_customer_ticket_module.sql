-- Fix: customer ticket uploads failed with SqlException 547 (CHECK violation).
-- Legacy databases carry CHK_CDN_Files_Module, which only admits the historical modules
-- ('tasks','tickets','chat','general'). Customer ticket files are stored under their own isolated
-- module 'customer-tickets' (0060), so the constraint is widened without dropping any module it
-- already allows: the existing definition is kept verbatim and OR-extended.
-- Idempotent: no-op when the constraint is absent or already admits 'customer-tickets'.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
DECLARE @definition nvarchar(max) = (
    SELECT cc.definition FROM sys.check_constraints cc
    WHERE cc.parent_object_id = OBJECT_ID(N'dbo.CDN_Files') AND cc.name = N'CHK_CDN_Files_Module');
IF @definition IS NOT NULL AND CHARINDEX(N'customer-tickets', @definition) = 0
BEGIN
    BEGIN TRANSACTION;
    ALTER TABLE dbo.CDN_Files DROP CONSTRAINT CHK_CDN_Files_Module;
    DECLARE @sql nvarchar(max) = N'ALTER TABLE dbo.CDN_Files WITH CHECK ADD CONSTRAINT CHK_CDN_Files_Module CHECK ('
        + @definition + N' OR [Module]=N''customer-tickets'')';
    EXEC sys.sp_executesql @sql;
    COMMIT TRANSACTION;
END;
