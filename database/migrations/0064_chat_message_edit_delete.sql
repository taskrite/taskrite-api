-- Additive: lets people edit and delete their own chat messages.
-- EditedAt marks an edited message ("edited" label); DeletedAt marks a deleted message, whose text is cleared so it
-- is never served again (replies quoting it show a "deleted message" placeholder). Both nullable, no backfill.
-- The API only offers edit/delete once both columns exist; before that, existing reads are unchanged.
-- Idempotent: each column is added only when missing.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.ChatMessages', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.ChatMessages', N'EditedAt') IS NULL
    ALTER TABLE dbo.ChatMessages ADD EditedAt datetime2(7) NULL;
IF OBJECT_ID(N'dbo.ChatMessages', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.ChatMessages', N'DeletedAt') IS NULL
    ALTER TABLE dbo.ChatMessages ADD DeletedAt datetime2(7) NULL;
