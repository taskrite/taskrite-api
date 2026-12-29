-- Conversation description and thread-only replies.
-- ChatGroups.Description: the "About" text in the details panel; set by the group's creator.
-- ChatMessages.ThreadOnly: a reply written in a thread without "also send to the conversation";
-- it stays in the thread panel and out of the conversation's message list.
-- Additive and idempotent. The API uses both columns only once they exist.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.ChatGroups', N'Description') IS NULL
    ALTER TABLE dbo.ChatGroups ADD Description nvarchar(500) NULL;
IF COL_LENGTH(N'dbo.ChatMessages', N'ThreadOnly') IS NULL
    ALTER TABLE dbo.ChatMessages ADD ThreadOnly bit NOT NULL CONSTRAINT DF_ChatMessages_ThreadOnly DEFAULT (0);
GO
