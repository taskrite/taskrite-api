-- Forward-only SOURCE. Owner applies 0037 -> 0038 -> 0039 -> 0040 -> 0041.
-- This file has not been executed or accepted against SQL Server.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Messages','SupportTicketId') IS NULL
    ALTER TABLE dbo.Messages ADD SupportTicketId int NULL;
IF COL_LENGTH('dbo.SupportMailOutbox','ExpectedCustomerMessageId') IS NULL
    ALTER TABLE dbo.SupportMailOutbox ADD ExpectedCustomerMessageId bigint NULL;
-- Bind recognized legacy replies to canonical IDs. Unknown legacy links remain hidden by the read filter.
-- Dynamic batch avoids SQL compilation against the pre-0041 Messages shape.
EXEC(N'UPDATE msg SET SupportTicketId=st.ID FROM dbo.Messages msg JOIN dbo.Support_Tickets st ON msg.Action_URL=CONCAT(''/crm/support-tickets/'',st.ID,''?productId='',st.Product_ID) WHERE msg.Icon=''ticket-reply'' AND msg.SupportTicketId IS NULL AND st.EmailMailboxId IS NULL;');
IF OBJECT_ID('dbo.SupportNotificationPreferences','U') IS NULL
CREATE TABLE dbo.SupportNotificationPreferences(
 UserId int NOT NULL,EventType varchar(32) NOT NULL,Enabled bit NOT NULL,
 CONSTRAINT PK_SupportNotificationPreferences PRIMARY KEY(UserId,EventType),
 CONSTRAINT CK_SupportNotificationPreferences_Event CHECK(EventType IN('TicketCreated','TicketAssigned','TicketTransferred','CustomerReplied','InternalNoteAdded','SLAWarning','SLABreached','SLAEscalated')));
IF OBJECT_ID('dbo.SupportReplyPresence','U') IS NULL
CREATE TABLE dbo.SupportReplyPresence(
 TicketId int NOT NULL,UserId int NOT NULL,ConnectionId nvarchar(128) NOT NULL,ExpiresAt datetime2 NOT NULL,
 CONSTRAINT PK_SupportReplyPresence PRIMARY KEY(TicketId,UserId,ConnectionId));
IF OBJECT_ID('dbo.SupportEscalationPolicies','U') IS NULL
CREATE TABLE dbo.SupportEscalationPolicies(
 ProductId int NOT NULL CONSTRAINT PK_SupportEscalationPolicies PRIMARY KEY,
 Enabled bit NOT NULL,WarningMinutes int NULL,EscalationMinutes int NULL,
 NotifyAssignee bit NOT NULL,RecipientUserIds nvarchar(4000) NOT NULL,MandatorySla bit NOT NULL,
 Version bigint NOT NULL,
 CONSTRAINT CK_SupportEscalationPolicies_Timing CHECK((WarningMinutes IS NULL OR WarningMinutes BETWEEN 1 AND 525600) AND (EscalationMinutes IS NULL OR EscalationMinutes BETWEEN 0 AND 525600)),
 CONSTRAINT CK_SupportEscalationPolicies_Json CHECK(ISJSON(RecipientUserIds)=1));
-- One schedule per canonical ticket + target; deadlines only tighten. No second ticket/SLA model.
IF OBJECT_ID('dbo.SupportEscalationSchedule','U') IS NULL
CREATE TABLE dbo.SupportEscalationSchedule(
 TicketId int NOT NULL,Target varchar(16) NOT NULL,Deadline datetimeoffset NOT NULL,
 AvailableAt datetime2 NOT NULL,LeaseToken uniqueidentifier NULL,LeaseUntil datetime2 NULL,
 Generation bigint NOT NULL DEFAULT(0),Attempts int NOT NULL DEFAULT(0),LastCode varchar(32) NULL,
 CONSTRAINT PK_SupportEscalationSchedule PRIMARY KEY(TicketId,Target),
 CONSTRAINT CK_SupportEscalationSchedule_Target CHECK(Target IN('FirstResponse','Resolution')));
IF OBJECT_ID('dbo.SupportEscalationEvents','U') IS NULL
CREATE TABLE dbo.SupportEscalationEvents(
 TicketId int NOT NULL,Target varchar(16) NOT NULL,Deadline datetimeoffset NOT NULL,
 EventType varchar(32) NOT NULL,PolicyVersion bigint NOT NULL,CreatedAt datetimeoffset NOT NULL DEFAULT(SYSDATETIMEOFFSET()),
 CONSTRAINT PK_SupportEscalationEvents PRIMARY KEY(TicketId,Target,Deadline,EventType));
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.SupportEscalationSchedule') AND name='IX_SupportEscalationSchedule_Due')
 CREATE INDEX IX_SupportEscalationSchedule_Due ON dbo.SupportEscalationSchedule(AvailableAt,TicketId) INCLUDE(Target,LeaseUntil);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.SupportReplyPresence') AND name='IX_SupportReplyPresence_Expiry')
 CREATE INDEX IX_SupportReplyPresence_Expiry ON dbo.SupportReplyPresence(ExpiresAt);
COMMIT;
