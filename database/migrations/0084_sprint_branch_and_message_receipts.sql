-- Columns and one table the API uses but no migration created, so on a new install planning a sprint, reading a
-- task's commits and storing a notification failed. Databases from before the migration catalog already have them.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.TaskSprints', N'CreatedBy') IS NULL
    ALTER TABLE dbo.TaskSprints ADD CreatedBy int NULL;
IF COL_LENGTH(N'dbo.TaskSprints', N'UpdatedAt') IS NULL
    ALTER TABLE dbo.TaskSprints ADD UpdatedAt datetime NULL;
IF COL_LENGTH(N'dbo.TaskSprints', N'UpdatedBy') IS NULL
    ALTER TABLE dbo.TaskSprints ADD UpdatedBy int NULL;
IF COL_LENGTH(N'dbo.TaskSprints', N'CompletedAt') IS NULL
    ALTER TABLE dbo.TaskSprints ADD CompletedAt datetime NULL;

-- The commit a task branch started from, and the GitLab connection it belongs to.
IF COL_LENGTH(N'dbo.Tasks', N'BranchStartSha') IS NULL
    ALTER TABLE dbo.Tasks ADD BranchStartSha nvarchar(100) NULL;
IF COL_LENGTH(N'dbo.Tasks', N'GitLabIntegrationId') IS NULL
    ALTER TABLE dbo.Tasks ADD GitLabIntegrationId int NULL;

-- Which messages were already handled, so a repeated delivery does not send an email or notification twice.
IF SCHEMA_ID(N'Messaging') IS NULL
    EXEC(N'CREATE SCHEMA Messaging');
IF OBJECT_ID(N'Messaging.ProcessedMessages', N'U') IS NULL
    CREATE TABLE Messaging.ProcessedMessages
    (
        MessageId uniqueidentifier NOT NULL,
        MessageType nvarchar(150) NOT NULL,
        ProcessedAtUtc datetime2 NOT NULL,
        CONSTRAINT PK_ProcessedMessages PRIMARY KEY (MessageId, MessageType)
    );
