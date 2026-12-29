-- Additive receipt/tombstone storage. Execute only through DatabaseMigrator after operator target review.
-- The runner owns the transaction and history. Never independently COMMIT or delete receipts on rollback.
SET XACT_ABORT ON;
IF @@TRANCOUNT <> 1 THROW 51052, 'Receipt migration requires the migrator transaction.', 1;
IF OBJECT_ID(N'dbo.SupportTicketCreateReceipts',N'U') IS NOT NULL
    THROW 51052, 'Unrecorded receipt schema already exists; review reconcile output rather than adopting it.', 1;

CREATE TABLE dbo.SupportTicketCreateReceipts
(
    AccountId int NOT NULL,
    ProductId int NOT NULL,
    ActorUserId int NOT NULL,
    KeyHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    PayloadHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    TicketId int NOT NULL,
    CreatedAt datetime2(7) NOT NULL,
    ReplayUntil datetime2(7) NOT NULL,
    CONSTRAINT PK_SupportTicketCreateReceipts PRIMARY KEY CLUSTERED(AccountId,ProductId,ActorUserId,KeyHash),
    CONSTRAINT CK_SupportTicketCreateReceipts_Scope CHECK(AccountId>0 AND ProductId>0 AND ActorUserId>0 AND TicketId>0),
    CONSTRAINT CK_SupportTicketCreateReceipts_KeyHash CHECK(KeyHash NOT LIKE '%[^0-9A-F]%'),
    CONSTRAINT CK_SupportTicketCreateReceipts_PayloadHash CHECK(PayloadHash NOT LIKE '%[^0-9A-F]%'),
    CONSTRAINT CK_SupportTicketCreateReceipts_ReplayWindow CHECK(ReplayUntil>=CreatedAt)
);
-- No FKs/cascades: retain the scoped tombstone even when a ticket/user/product/account is hard-deleted.
-- Repository authorization and active creator/product checks precede every replay; no cross-scope FK is implied.
-- ReplayUntil is advisory. Do not expire/delete rows or release old keys without a separately reviewed policy.
