-- Forward-only source, NOT EXECUTED. Owner order: 0037 -> 0038 -> 0039 -> 0040 -> 0041 -> 0042.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SupportCannedResponses','U') IS NULL
CREATE TABLE dbo.SupportCannedResponses(
 Id bigint IDENTITY PRIMARY KEY,ProductId int NOT NULL,Name nvarchar(200) NOT NULL,Description nvarchar(1000) NOT NULL,
 Category nvarchar(100) NOT NULL,Scope varchar(16) NOT NULL,Content nvarchar(max) NOT NULL,Visibility varchar(16) NOT NULL,
 CreatedBy int NOT NULL,UpdatedAt datetimeoffset NOT NULL DEFAULT(SYSDATETIMEOFFSET()),Version bigint NOT NULL DEFAULT(1),
 Status varchar(16) NOT NULL,DepartmentId int NULL,MailboxId uniqueidentifier NULL,
 CONSTRAINT CK_SupportCannedResponses_Scope CHECK(
  (Scope IN('Product','Personal') AND DepartmentId IS NULL AND MailboxId IS NULL) OR
  (Scope='Department' AND DepartmentId IS NOT NULL AND MailboxId IS NULL) OR
  (Scope='Mailbox' AND DepartmentId IS NULL AND MailboxId IS NOT NULL)),
 CONSTRAINT CK_SupportCannedResponses_State CHECK(Status IN('Active','Archived') AND ((Scope='Personal' AND Visibility='private') OR (Scope<>'Personal' AND Visibility='scope'))));
IF OBJECT_ID('dbo.SupportCannedFavorites','U') IS NULL
CREATE TABLE dbo.SupportCannedFavorites(UserId int NOT NULL,TemplateId bigint NOT NULL,PRIMARY KEY(UserId,TemplateId),FOREIGN KEY(TemplateId) REFERENCES dbo.SupportCannedResponses(Id));
IF OBJECT_ID('dbo.SupportInboxViews','U') IS NULL
CREATE TABLE dbo.SupportInboxViews(Id bigint IDENTITY PRIMARY KEY,ProductId int NOT NULL,UserId int NOT NULL,Name nvarchar(120) NOT NULL,MailboxId uniqueidentifier NULL,FiltersJson nvarchar(2000) NOT NULL,Version bigint NOT NULL DEFAULT(1),CHECK(ISJSON(FiltersJson)=1));
-- Extends the existing SupportMailAudit trail; template scope need not have a mailbox.
ALTER TABLE dbo.SupportMailAudit ALTER COLUMN MailboxId uniqueidentifier NULL;
IF COL_LENGTH('dbo.SupportMailAudit','TemplateId') IS NULL ALTER TABLE dbo.SupportMailAudit ADD TemplateId bigint NULL;
IF COL_LENGTH('dbo.SupportMailAudit','TemplateVersion') IS NULL ALTER TABLE dbo.SupportMailAudit ADD TemplateVersion bigint NULL;
IF COL_LENGTH('dbo.SupportMailOutbox','SignatureText') IS NULL ALTER TABLE dbo.SupportMailOutbox ADD SignatureText nvarchar(6002) NULL;
IF COL_LENGTH('dbo.SupportMailOutbox','SignatureMailboxVersion') IS NULL ALTER TABLE dbo.SupportMailOutbox ADD SignatureMailboxVersion bigint NULL;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.SupportCannedResponses') AND name='IX_SupportCannedResponses_Product') CREATE INDEX IX_SupportCannedResponses_Product ON dbo.SupportCannedResponses(ProductId,Status,UpdatedAt DESC,Id DESC);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.SupportInboxViews') AND name='IX_SupportInboxViews_Owner') CREATE INDEX IX_SupportInboxViews_Owner ON dbo.SupportInboxViews(ProductId,UserId,Id);
COMMIT;
