-- Additive Microsoft 365 email companions. No credentials or live Graph calls.
-- Apply only with the matching application release; downgrade requires a separate reviewed plan.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Support_Tickets','EmailMailboxId') IS NULL
BEGIN
 CREATE TABLE dbo.SupportMailConnections (
  Id uniqueidentifier NOT NULL PRIMARY KEY, AccountId int NOT NULL, ProductId int NOT NULL,
  OwnerUserId int NOT NULL, TenantId uniqueidentifier NOT NULL, ObjectId uniqueidentifier NOT NULL,
  Address nvarchar(254) NOT NULL, DisplayName nvarchar(200) NOT NULL, InboxId nvarchar(2048) NOT NULL,
  CacheCipher nvarchar(max) NULL, HomeAccountId nvarchar(256) NULL,
  Status varchar(30) NOT NULL DEFAULT 'Connected', LastSyncAt datetimeoffset NULL,
  CreatedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(), Version bigint NOT NULL DEFAULT 1,
  CONSTRAINT UQ_SupportMailPhysicalMailbox UNIQUE(TenantId,ObjectId),
  CONSTRAINT UQ_SupportMailConnectionScope UNIQUE(Id,AccountId,ProductId),
  CONSTRAINT CK_SupportMailConnectionStatus CHECK(Status IN ('Connected','Disconnected','ReconnectRequired'))
 );
 CREATE TABLE dbo.SupportMailOAuthStates (
  Id uniqueidentifier NOT NULL PRIMARY KEY, StateHash binary(32) NOT NULL UNIQUE,
  AccountId int NOT NULL, ProductId int NOT NULL, UserId int NOT NULL,
  SessionId uniqueidentifier NOT NULL, SessionExpires bigint NOT NULL, NonceHash binary(32) NOT NULL,
  VerifierCipher nvarchar(max) NOT NULL, ExpiresAt datetimeoffset NOT NULL, ConsumedAt datetimeoffset NULL
 );
 CREATE TABLE dbo.SupportMailboxes (
  Id uniqueidentifier NOT NULL PRIMARY KEY, ConnectionId uniqueidentifier NOT NULL UNIQUE,
  AccountId int NOT NULL, ProductId int NOT NULL, Name nvarchar(200) NOT NULL,
  DepartmentId int NOT NULL, SettingsJson nvarchar(max) NOT NULL,
  Status varchar(20) NOT NULL DEFAULT 'Paused', SyncHealth varchar(30) NOT NULL DEFAULT 'NotStarted',
  ActivatedAt datetimeoffset NULL, CutoffAt datetimeoffset NULL, LastSyncAt datetimeoffset NULL,
  CursorCipher nvarchar(max) NULL, NextSyncAt datetimeoffset NULL, LeaseId uniqueidentifier NULL, LeaseUntil datetimeoffset NULL,
  Version bigint NOT NULL DEFAULT 1,
  CONSTRAINT UQ_SupportMailboxScope UNIQUE(Id,AccountId,ProductId),
  CONSTRAINT FK_SupportMailboxConnection FOREIGN KEY(ConnectionId,AccountId,ProductId) REFERENCES dbo.SupportMailConnections(Id,AccountId,ProductId),
  CONSTRAINT CK_SupportMailboxStatus CHECK(Status IN ('Paused','Active')),
  CONSTRAINT CK_SupportMailboxSettings CHECK(ISJSON(SettingsJson)=1)
 );
 CREATE TABLE dbo.SupportMailPermissions (
  Id bigint IDENTITY PRIMARY KEY, MailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  UserId int NULL, DepartmentId int NULL, Permissions int NOT NULL,
  CONSTRAINT CK_SupportMailPrincipal CHECK((UserId IS NOT NULL AND DepartmentId IS NULL) OR (UserId IS NULL AND DepartmentId IS NOT NULL)),
  CONSTRAINT CK_SupportMailPermissionMask CHECK(Permissions BETWEEN 1 AND 2047)
 );
 CREATE INDEX IX_SupportMailboxSyncDue ON dbo.SupportMailboxes(Status,NextSyncAt,LeaseUntil) INCLUDE(ConnectionId,CutoffAt);
 CREATE UNIQUE INDEX UX_SupportMailUserGrant ON dbo.SupportMailPermissions(MailboxId,UserId) WHERE UserId IS NOT NULL;
 CREATE UNIQUE INDEX UX_SupportMailDepartmentGrant ON dbo.SupportMailPermissions(MailboxId,DepartmentId) WHERE DepartmentId IS NOT NULL;
 ALTER TABLE dbo.Support_Tickets ADD EmailMailboxId uniqueidentifier NULL;
 ALTER TABLE dbo.Support_Tickets ALTER COLUMN Created_By int NULL;
 ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT CK_SupportTicketRequester CHECK(Created_By IS NOT NULL OR EmailMailboxId IS NOT NULL);
 ALTER TABLE dbo.Support_Tickets ADD CONSTRAINT FK_SupportTicketMailbox FOREIGN KEY(EmailMailboxId) REFERENCES dbo.SupportMailboxes(Id);
 CREATE INDEX IX_SupportTicketMailQueue ON dbo.Support_Tickets(Product_ID,EmailMailboxId,Is_Deleted,ID) INCLUDE(To_Department,Assigned_To,Status);
 CREATE TABLE dbo.SupportMailTicketState (
  TicketId int NOT NULL PRIMARY KEY REFERENCES dbo.Support_Tickets(ID),
  ProductId int NOT NULL, SourceMailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  RequesterAddress nvarchar(254) NOT NULL, RequesterName nvarchar(200) NOT NULL,
  ConversationHash binary(32) NULL, ReferenceHash binary(32) NOT NULL UNIQUE,
  ReferenceCipher nvarchar(max) NOT NULL, ReferenceRecordId uniqueidentifier NOT NULL,
  ReceivedAt datetimeoffset NOT NULL, FirstResponseDueAt datetimeoffset NOT NULL, ResolutionDueAt datetimeoffset NOT NULL,
  FirstRespondedAt datetimeoffset NULL, ResolvedAt datetimeoffset NULL, Version bigint NOT NULL DEFAULT 1, ScopeVersion bigint NOT NULL DEFAULT 1
 );
 CREATE INDEX IX_SupportMailConversation ON dbo.SupportMailTicketState(SourceMailboxId,ConversationHash);
 CREATE TABLE dbo.SupportMailMessages (
  Id bigint IDENTITY PRIMARY KEY, SourceMailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  GraphIdHash binary(32) NOT NULL, InternetIdHash binary(32) NULL,
  TicketId int NULL REFERENCES dbo.Support_Tickets(ID), ResponseId int NULL,
  Kind varchar(20) NOT NULL, Text nvarchar(max) NOT NULL, Author nvarchar(254) NOT NULL,
  InternetId nvarchar(512) NULL, ReferencesHeader nvarchar(MAX) NULL,
  CreatedAt datetimeoffset NOT NULL, SuppressionReason varchar(50) NULL,
  CONSTRAINT UQ_SupportMailGraphMessage UNIQUE(SourceMailboxId,GraphIdHash),
  CONSTRAINT CK_SupportMailMessageKind CHECK(Kind IN ('Inbound','Suppressed'))
 );
 CREATE UNIQUE INDEX UX_SupportMailInternetMessage ON dbo.SupportMailMessages(SourceMailboxId,InternetIdHash) WHERE InternetIdHash IS NOT NULL;
 CREATE TABLE dbo.SupportMailEntries (
  Id bigint IDENTITY PRIMARY KEY, TicketId int NOT NULL REFERENCES dbo.Support_Tickets(ID),
  ResponseId int NOT NULL, Kind varchar(20) NOT NULL, ActorUserId int NULL,
  Text nvarchar(max) NOT NULL, RequestId uniqueidentifier NOT NULL,
  CreatedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
  CONSTRAINT UQ_SupportMailEntryRequest UNIQUE(TicketId,RequestId),
  CONSTRAINT CK_SupportMailEntryKind CHECK(Kind IN ('PublicReply','InternalNote','Acknowledgment'))
 );
 CREATE TABLE dbo.SupportMailOutbox (
  Id uniqueidentifier NOT NULL PRIMARY KEY, EntryId bigint NOT NULL UNIQUE REFERENCES dbo.SupportMailEntries(Id),
  TicketId int NOT NULL REFERENCES dbo.Support_Tickets(ID), MailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  ActorUserId int NULL, ActorSessionId uniqueidentifier NULL, ActorSessionExpires bigint NULL, TicketVersion bigint NOT NULL,
  State varchar(30) NOT NULL DEFAULT 'Pending', DraftIdCipher nvarchar(max) NULL,
  InternetId nvarchar(512) NULL, InternetIdHash binary(32) NULL,
  NextAttemptAt datetimeoffset NULL, LeaseId uniqueidentifier NULL, LeaseUntil datetimeoffset NULL,
  LastCode varchar(80) NULL, SubmittedAt datetimeoffset NULL,
  CONSTRAINT CK_SupportMailDeliveryState CHECK(State IN ('Pending','Preparing','DraftReady','Sending','Submitted','NeedsReview','Cancelled'))
 );
 CREATE UNIQUE INDEX UX_SupportMailOutboundInternetId ON dbo.SupportMailOutbox(MailboxId,InternetIdHash) WHERE InternetIdHash IS NOT NULL;
 CREATE INDEX IX_SupportMailOutboxDue ON dbo.SupportMailOutbox(State,NextAttemptAt,LeaseUntil,EntryId);
 CREATE TABLE dbo.SupportMailAttachments (
  Id bigint IDENTITY PRIMARY KEY, MessageId bigint NOT NULL REFERENCES dbo.SupportMailMessages(Id),
  AttachmentHash binary(32) NOT NULL, GraphIdCipher nvarchar(max) NOT NULL,
  RecordId uniqueidentifier NOT NULL, ActorUserId int NOT NULL, UploadRequestId uniqueidentifier NOT NULL UNIQUE,
  Name nvarchar(255) NOT NULL, ContentType nvarchar(200) NOT NULL, Size bigint NOT NULL,
  Inline bit NOT NULL, ContentId nvarchar(512) NULL, CdnFileId int NULL,
  State varchar(30) NOT NULL DEFAULT 'Pending', LastCode varchar(80) NULL,
  CONSTRAINT UQ_SupportMailAttachment UNIQUE(MessageId,AttachmentHash),
  CONSTRAINT CK_SupportMailAttachmentSize CHECK(Size>=0)
 );
 CREATE TABLE dbo.SupportMailTransfers (
  Id bigint IDENTITY PRIMARY KEY, TicketId int NOT NULL REFERENCES dbo.Support_Tickets(ID),
  FromMailboxId uniqueidentifier NOT NULL, ToMailboxId uniqueidentifier NOT NULL,
  FromDepartmentId int NOT NULL, ToDepartmentId int NOT NULL, ActorUserId int NULL,
  Reason nvarchar(200) NOT NULL, RequestId uniqueidentifier NOT NULL,
  CreatedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
  CONSTRAINT UQ_SupportMailTransferRequest UNIQUE(TicketId,RequestId)
 );
 CREATE TABLE dbo.SupportMailRules (
  MailboxId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.SupportMailboxes(Id),
  RulesJson nvarchar(max) NOT NULL, Version bigint NOT NULL DEFAULT 1,
  CONSTRAINT CK_SupportMailRules CHECK(ISJSON(RulesJson)=1)
 );
 CREATE TABLE dbo.SupportMailSubscriptions (
  MailboxId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.SupportMailboxes(Id),
  SubscriptionId nvarchar(200) NOT NULL UNIQUE, TenantId uniqueidentifier NOT NULL,
  ClientStateHash binary(32) NOT NULL, Resource nvarchar(512) NOT NULL,
  ExpiresAt datetimeoffset NOT NULL, RenewAfter datetimeoffset NOT NULL,
  State varchar(20) NOT NULL DEFAULT 'Active',
  CONSTRAINT CK_SupportMailSubscriptionState CHECK(State IN ('Pending','Active'))
 );
 CREATE TABLE dbo.SupportMailAudit (
  Id bigint IDENTITY PRIMARY KEY, MailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  TicketId int NULL, ActorUserId int NULL, Action varchar(80) NOT NULL,
  CreatedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET()
 );
 CREATE TABLE dbo.SupportMailBackfillApprovals (
  TokenHash binary(32) NOT NULL PRIMARY KEY, MailboxId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailboxes(Id),
  UserId int NOT NULL, CutoffAt datetimeoffset NOT NULL, ExpiresAt datetimeoffset NOT NULL, ConsumedAt datetimeoffset NULL
 );
END;
-- All existing interactive read/write paths use this updatable view. Email processing uses
-- the canonical table plus fresh mailbox ACL. CHECK OPTION prevents legacy writes crossing the boundary.
IF OBJECT_ID(N'dbo.Support_Tickets_Interactive', N'V') IS NULL
 EXEC(N'CREATE VIEW dbo.Support_Tickets_Interactive AS SELECT * FROM dbo.Support_Tickets WHERE EmailMailboxId IS NULL WITH CHECK OPTION');
COMMIT;
