-- Additive: idempotency receipts for support ticket public replies (Support-Reply-Idempotency: v1).
-- Promoted from database/quality-drafts/0057_support_ticket_reply_receipts.sql under its own catalog number;
-- the API only advertises reply receipts once this table exists (SupportOperations:ReplyReceiptsEnabled
-- alone is no longer enough). Receipt rows are kept as tombstones when a reply is deleted.
-- Idempotent: no-op when the table already exists.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.SupportTicketReplyReceipts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SupportTicketReplyReceipts
    (
        AccountId int NOT NULL,
        ProductId int NOT NULL,
        TicketId int NOT NULL,
        ActorUserId int NOT NULL,
        KeyHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        PayloadHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        ResponseId int NOT NULL,
        CreatedAt datetime2(7) NOT NULL,
        CONSTRAINT PK_SupportTicketReplyReceipts PRIMARY KEY CLUSTERED(AccountId,ProductId,TicketId,ActorUserId,KeyHash),
        CONSTRAINT CK_SupportTicketReplyReceipts_Scope CHECK(AccountId>0 AND ProductId>0 AND TicketId>0 AND ActorUserId>0 AND ResponseId>0),
        CONSTRAINT CK_SupportTicketReplyReceipts_KeyHash CHECK(KeyHash NOT LIKE '%[^0-9A-F]%'),
        CONSTRAINT CK_SupportTicketReplyReceipts_PayloadHash CHECK(PayloadHash NOT LIKE '%[^0-9A-F]%')
    );
END;
