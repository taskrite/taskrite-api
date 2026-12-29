-- Tables of three features that are off by default and could not be switched on in a new installation:
--  * chat messages that are stored once even when the client sends them again (Chat:DurableMessages:Enabled);
--  * the notification outbox (Notifications:TransactionalOutbox:Enabled and Notifications:OutboxDispatcher:Enabled),
--    which saves a notification together with the change it belongs to and sends it afterwards;
--  * requests for an update on a task or ticket (DeliveryControl:FollowUps:Enabled), which need the outbox.
-- The API checks these tables column by column and key by key, so a changed table switches its feature off.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.NotificationOutboxV1',N'U') IS NULL
BEGIN
CREATE TABLE dbo.NotificationOutboxV1(
 EventId uniqueidentifier NOT NULL,
 DedupKey binary(32) NOT NULL,
 EventType nvarchar(40) NOT NULL,
 SchemaVersion int NOT NULL,
 AccountId int NOT NULL,
 ProductId int NOT NULL,
 AggregateId int NOT NULL,
 OperationId nvarchar(128) NOT NULL,
 Payload nvarchar(max) NOT NULL,
 PayloadHash binary(32) NOT NULL,
 CreatedAt datetime2(7) NOT NULL,
 AvailableAt datetime2(7) NOT NULL,
 State tinyint NOT NULL,
 AttemptCount int NOT NULL,
 LeaseOwner uniqueidentifier NULL,
 LeaseUntil datetime2(7) NULL,
 LeaseGeneration bigint NOT NULL,
 LastErrorCode varchar(64) NULL,
 CompletedAt datetime2(7) NULL,
 CorrelationId uniqueidentifier NOT NULL,
 CONSTRAINT PK_NotificationOutboxV1 PRIMARY KEY CLUSTERED(EventId),
 CONSTRAINT CK_NotificationOutboxV1_State CHECK(State>=0 AND State<=3),
 CONSTRAINT CK_NotificationOutboxV1_Attempts CHECK(AttemptCount>=0 AND LeaseGeneration>=0),
 CONSTRAINT CK_NotificationOutboxV1_Scope CHECK(AccountId>0 AND ProductId>0 AND AggregateId>0 AND SchemaVersion=1)
);
CREATE UNIQUE INDEX UX_NotificationOutboxV1_Dedup ON dbo.NotificationOutboxV1(DedupKey);
CREATE INDEX IX_NotificationOutboxV1_Due ON dbo.NotificationOutboxV1(State,AvailableAt,CreatedAt);
END;
IF OBJECT_ID(N'dbo.ChatMessageIntentsV1',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.ChatMessageIntentsV1(
  AccountId int NOT NULL,ProductId int NOT NULL,GroupId int NOT NULL,SenderId int NOT NULL,
  ClientMessageKey varbinary(128) NOT NULL,FingerprintVersion int NOT NULL,PayloadHash binary(32) NOT NULL,
  MessageId int NOT NULL,MentionUserIdsJson nvarchar(max) NOT NULL,CreatedAt datetime2(7) NOT NULL,
  CONSTRAINT PK_ChatMessageIntentsV1 PRIMARY KEY(AccountId,ProductId,GroupId,SenderId,ClientMessageKey),
  CONSTRAINT UX_ChatMessageIntentsV1_Message UNIQUE(MessageId),
  CONSTRAINT CK_ChatMessageIntentsV1_Version CHECK(FingerprintVersion=1),
  CONSTRAINT CK_ChatMessageIntentsV1_Mentions CHECK(ISJSON(MentionUserIdsJson)=1),
  CONSTRAINT CK_ChatMessageIntentsV1_Key CHECK(DATALENGTH(ClientMessageKey)>=1 AND DATALENGTH(ClientMessageKey)<=128)
 );
END;
IF OBJECT_ID(N'dbo.ChatMessageAttachmentLinksV1',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.ChatMessageAttachmentLinksV1(
  MessageId int NOT NULL,FileId int NOT NULL,
  CONSTRAINT PK_ChatMessageAttachmentLinksV1 PRIMARY KEY(MessageId,FileId),
  CONSTRAINT FK_ChatMessageAttachmentLinksV1_Message FOREIGN KEY(MessageId) REFERENCES dbo.ChatMessages(Id) ON DELETE CASCADE,
  CONSTRAINT FK_ChatMessageAttachmentLinksV1_File FOREIGN KEY(FileId) REFERENCES dbo.CDN_Files(ID)
 );
END;
IF OBJECT_ID(N'dbo.DeliveryFollowups',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.DeliveryFollowups(
  Id int IDENTITY PRIMARY KEY,ProductId int NOT NULL,WorkType nvarchar(16) NOT NULL,WorkId int NOT NULL,
  RequestedByUserId int NOT NULL,RequestedToUserId int NOT NULL,OperationId uniqueidentifier NOT NULL,
  RequestedAt datetimeoffset(7) NOT NULL,LastReminderAt datetimeoffset(7) NULL,RespondedAt datetimeoffset(7) NULL,
  ResponseReferenceId int NULL,ResponseText nvarchar(4000) NULL,Status nvarchar(32) NOT NULL,CancellationReason nvarchar(64) NULL,
  CONSTRAINT CK_DeliveryFollowups_Type CHECK(WorkType IN ('Task','Ticket')),
  CONSTRAINT CK_DeliveryFollowups_Status CHECK(Status IN ('awaitingResponse','answered','cancelled')),
  CONSTRAINT CK_DeliveryFollowups_Identity CHECK(ProductId>0 AND WorkId>0 AND RequestedByUserId>0 AND RequestedToUserId>0)
 );
 CREATE UNIQUE INDEX UX_DeliveryFollowups_Operation ON dbo.DeliveryFollowups(ProductId,RequestedByUserId,OperationId);
 CREATE UNIQUE INDEX UX_DeliveryFollowups_Open ON dbo.DeliveryFollowups(ProductId,WorkType,WorkId,RequestedToUserId) WHERE Status='awaitingResponse';
 CREATE INDEX IX_DeliveryFollowups_Requester ON dbo.DeliveryFollowups(ProductId,RequestedByUserId,RequestedAt);
 CREATE INDEX IX_DeliveryFollowups_Recipient ON dbo.DeliveryFollowups(ProductId,RequestedToUserId,Status);
 CREATE INDEX IX_DeliveryFollowups_Reconcile ON dbo.DeliveryFollowups(Status,Id);
END;
IF OBJECT_ID(N'dbo.DeliveryFollowupEvents',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.DeliveryFollowupEvents(
  Id int IDENTITY PRIMARY KEY,FollowupId int NOT NULL,OperationId uniqueidentifier NOT NULL,
  ActorUserId int NOT NULL,Kind nvarchar(32) NOT NULL,CreatedAt datetimeoffset(7) NOT NULL,Text nvarchar(4000) NULL,
  CONSTRAINT FK_DeliveryFollowupEvents_Request FOREIGN KEY(FollowupId) REFERENCES dbo.DeliveryFollowups(Id),
  CONSTRAINT CK_DeliveryFollowupEvents_Kind CHECK(Kind IN ('requested','reminder','answered','cancelled','invalidated')),
  CONSTRAINT UX_DeliveryFollowupEvents_Operation UNIQUE(FollowupId,OperationId)
 );
 CREATE INDEX IX_DeliveryFollowupEvents_Reminders ON dbo.DeliveryFollowupEvents(FollowupId,Kind,CreatedAt);
END;
