-- Deleting a product marks it instead of removing it: its tasks, departments, tickets and chats stay, and clearing
-- Deleted_At restores everything. Every access rule of the API treats a marked product as if it did not exist.
-- The API reads this column, so run this migration before starting the new version.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.Products', N'Deleted_At') IS NULL
    ALTER TABLE dbo.Products ADD Deleted_At datetime2(0) NULL;
