-- Forward-only proposal. The reviewed 57-file lineage catalog remains immutable.
-- Execute only with the DatabaseMigrator-owned transaction after catalog continuation review.
SET XACT_ABORT ON;
IF @@TRANCOUNT <> 1 THROW 51057, 'Reply receipt migration requires the migrator transaction.', 1;
IF OBJECT_ID(N'dbo.SupportTicketReplyReceipts',N'U') IS NOT NULL
    THROW 51057, 'Unrecorded reply receipt schema requires reconciliation.', 1;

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
-- Retain tombstones on reply deletion. A rollback of the application keeps receipt rows.
