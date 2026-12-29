-- Chat read watermark.
-- ChatGroupMembers.LastReadMessageId: every message of the conversation with an Id at or below it was
-- read by the member when the conversation was last marked read. The unread count only looks at
-- messages above it, so the conversation list no longer scans a conversation's whole history for
-- every member on every refresh. NULL (existing rows) means "no watermark yet": the count then reads
-- the whole conversation as before, and the next mark-read sets it.
-- The two indexes serve the unread count: messages of a conversation by Id, and the read row of a
-- message for a user. The read-row index is created only when no index already starts with
-- ChatMessageId (older databases carry UQ_ChatMessageReads on (ChatMessageId, UserId)).
-- Additive and idempotent. The API uses the column only once it exists.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF COL_LENGTH(N'dbo.ChatGroupMembers', N'LastReadMessageId') IS NULL
    ALTER TABLE dbo.ChatGroupMembers ADD LastReadMessageId int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ChatMessages_Group_Id' AND object_id = OBJECT_ID(N'dbo.ChatMessages'))
    CREATE INDEX IX_ChatMessages_Group_Id ON dbo.ChatMessages (GroupId, Id) INCLUDE (UserId);
IF NOT EXISTS (
    SELECT 1
    FROM sys.index_columns ic
    INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE ic.object_id = OBJECT_ID(N'dbo.ChatMessageReads') AND ic.key_ordinal = 1 AND c.name = N'ChatMessageId')
    CREATE INDEX IX_ChatMessageReads_Message_User ON dbo.ChatMessageReads (ChatMessageId, UserId);
GO
