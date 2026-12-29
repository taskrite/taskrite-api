-- Who added a task attachment. Databases from before the migration catalog already have this column; new installs
-- were created without it. The API lets the uploader delete an attachment, so it has to be known.
-- Rows added before this migration keep NULL; only members who may delete tasks can remove those.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.TaskAttachments', N'UploadedBy') IS NULL
    ALTER TABLE dbo.TaskAttachments
        ADD UploadedBy int NULL CONSTRAINT FK_TaskAttachments_UploadedBy REFERENCES dbo.Users(ID);
