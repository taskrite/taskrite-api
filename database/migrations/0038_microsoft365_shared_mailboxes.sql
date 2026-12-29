-- Forward-only extension; 0037 must already have completed. Never runs Graph or modifies credentials.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SupportMailConnections','U') IS NULL OR OBJECT_ID('dbo.Support_Tickets_Interactive','V') IS NULL
 THROW 50380, 'Migration 0037 must complete before 0038.', 1;
IF COL_LENGTH('dbo.SupportMailConnections','ConnectionKind') IS NULL
BEGIN
 ALTER TABLE dbo.SupportMailConnections ADD ConnectionKind varchar(20) NOT NULL CONSTRAINT DF_SupportMailConnectionKind DEFAULT 'Personal', OrganizationProfile nvarchar(80) NULL;
 EXEC('ALTER TABLE dbo.SupportMailConnections ADD CONSTRAINT CK_SupportMailConnectionKind CHECK((ConnectionKind=''Personal'' AND OrganizationProfile IS NULL) OR (ConnectionKind=''Organization'' AND OrganizationProfile IS NOT NULL AND CacheCipher IS NULL AND HomeAccountId IS NULL))');
 ALTER TABLE dbo.SupportMailConnections DROP CONSTRAINT UQ_SupportMailPhysicalMailbox;
 EXEC('CREATE UNIQUE INDEX UX_SupportMailPersonalIdentity ON dbo.SupportMailConnections(TenantId,ObjectId) WHERE ConnectionKind=''Personal''');
 EXEC('CREATE UNIQUE INDEX UX_SupportMailOrganizationProfile ON dbo.SupportMailConnections(OrganizationProfile) WHERE OrganizationProfile IS NOT NULL');
 ALTER TABLE dbo.SupportMailConnections ADD CONSTRAINT UQ_SupportMailConnectionTenant UNIQUE(Id,TenantId);
 -- SQL auto-names the original inline ConnectionId UNIQUE constraint. Resolve by its columns, not its name.
 DECLARE @unique sysname;
 SELECT @unique=kc.name FROM sys.key_constraints kc JOIN sys.index_columns ic ON ic.object_id=kc.parent_object_id AND ic.index_id=kc.unique_index_id
  JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id
  WHERE kc.parent_object_id=OBJECT_ID('dbo.SupportMailboxes') AND kc.type='UQ' AND col.name='ConnectionId'
   AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=ic.object_id AND x.index_id=ic.index_id AND x.key_ordinal>0)=1;
 IF @unique IS NULL THROW 50381, 'Expected 0037 single-mailbox constraint was not found.', 1;
 EXEC('ALTER TABLE dbo.SupportMailboxes DROP CONSTRAINT '+QUOTENAME(@unique));
 ALTER TABLE dbo.SupportMailboxes ADD TenantId uniqueidentifier NULL, ObjectId uniqueidentifier NULL, Address nvarchar(254) NULL, InboxId nvarchar(2048) NULL,
  MailboxKind varchar(20) NOT NULL CONSTRAINT DF_SupportMailboxKind DEFAULT 'Personal', VerificationFingerprint binary(32) NULL;
 EXEC('UPDATE m SET TenantId=c.TenantId,ObjectId=c.ObjectId,Address=c.Address,InboxId=c.InboxId FROM dbo.SupportMailboxes m JOIN dbo.SupportMailConnections c ON c.Id=m.ConnectionId');
 EXEC('ALTER TABLE dbo.SupportMailboxes ADD CONSTRAINT CK_SupportMailboxIdentity CHECK(MailboxKind IN (''Personal'',''Shared'') AND ((TenantId IS NULL AND ObjectId IS NULL AND Address IS NULL AND InboxId IS NULL AND MailboxKind=''Personal'') OR (TenantId IS NOT NULL AND ObjectId IS NOT NULL AND Address IS NOT NULL AND InboxId IS NOT NULL)))');
 EXEC('CREATE UNIQUE INDEX UX_SupportMailPhysicalMailbox ON dbo.SupportMailboxes(TenantId,ObjectId) WHERE ObjectId IS NOT NULL');
 EXEC('CREATE UNIQUE INDEX UX_SupportMailPersonalConnection ON dbo.SupportMailboxes(ConnectionId) WHERE MailboxKind=''Personal''');
 EXEC('ALTER TABLE dbo.SupportMailboxes ADD CONSTRAINT FK_SupportMailboxTenant FOREIGN KEY(ConnectionId,TenantId) REFERENCES dbo.SupportMailConnections(Id,TenantId)');
 CREATE INDEX IX_SupportMailboxesConnection ON dbo.SupportMailboxes(ConnectionId);
 ALTER TABLE dbo.SupportMailTicketState ADD ReplyMailboxId uniqueidentifier NULL CONSTRAINT FK_SupportMailReplyMailbox REFERENCES dbo.SupportMailboxes(Id);
 -- Preserve the source reply address, including tickets already transferred by the MVP.
 EXEC('UPDATE dbo.SupportMailTicketState SET ReplyMailboxId=SourceMailboxId');
 UPDATE o SET State=CASE WHEN State IN ('Preparing','Sending') THEN 'NeedsReview' ELSE 'Cancelled' END,LastCode='reply_identity_upgrade_review'
  FROM dbo.SupportMailOutbox o JOIN dbo.SupportMailTicketState s ON s.TicketId=o.TicketId
  WHERE o.MailboxId<>s.SourceMailboxId AND o.State IN ('Pending','DraftReady','Preparing','Sending');
END;
COMMIT;
