-- Pinned messages and muted conversations.
-- ChatMessagePins: messages pinned to the top of a conversation; any member can pin or unpin, one row per message.
-- ChatConversationMutes: per person; a muted conversation still counts unread messages but raises no alerts.
-- Additive and idempotent. The API offers both features only once these tables exist.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.ChatMessagePins', N'U') IS NULL
    CREATE TABLE dbo.ChatMessagePins (
        MessageId int NOT NULL CONSTRAINT PK_ChatMessagePins PRIMARY KEY CONSTRAINT FK_ChatMessagePins_Message REFERENCES dbo.ChatMessages (Id),
        GroupId int NOT NULL CONSTRAINT FK_ChatMessagePins_Group REFERENCES dbo.ChatGroups (Id),
        PinnedBy int NOT NULL CONSTRAINT FK_ChatMessagePins_User REFERENCES dbo.Users (ID),
        PinnedAt datetime2 NOT NULL CONSTRAINT DF_ChatMessagePins_PinnedAt DEFAULT (SYSUTCDATETIME())
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ChatMessagePins_GroupId' AND object_id = OBJECT_ID(N'dbo.ChatMessagePins'))
    CREATE INDEX IX_ChatMessagePins_GroupId ON dbo.ChatMessagePins (GroupId, PinnedAt DESC);
IF OBJECT_ID(N'dbo.ChatConversationMutes', N'U') IS NULL
    CREATE TABLE dbo.ChatConversationMutes (
        ConversationId int NOT NULL CONSTRAINT FK_ChatConversationMutes_Group REFERENCES dbo.ChatGroups (Id),
        UserId int NOT NULL CONSTRAINT FK_ChatConversationMutes_User REFERENCES dbo.Users (ID),
        MutedAt datetime2 NOT NULL CONSTRAINT DF_ChatConversationMutes_MutedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_ChatConversationMutes PRIMARY KEY (UserId, ConversationId)
    );
GO
