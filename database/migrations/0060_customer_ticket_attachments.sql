-- Additive: secure file sharing on customer tickets.
-- Bytes live in the existing private CDN storage (R2) as dbo.CDN_Files rows under module 'customer-tickets',
-- so plan limits (MaxUploadFileMb, StorageMb) and the deletion outbox apply unchanged.
-- This table only binds a file to a ticket/message and carries an opaque public key (no sequential ids leave the API).
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.CustomerTicketAttachments', N'U') IS NULL
    CREATE TABLE dbo.CustomerTicketAttachments(
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CustomerTicketAttachments PRIMARY KEY,
        PublicKey char(24) NOT NULL,
        ProductId int NOT NULL,
        CustomerId int NOT NULL,
        TicketId int NULL,
        MessageId int NULL,
        CdnFileId int NOT NULL,
        UploadedByType varchar(16) NOT NULL,
        UploadedByUserId int NULL,
        IsInternal bit NOT NULL CONSTRAINT DF_CustomerTicketAttachments_IsInternal DEFAULT(0),
        OriginalName nvarchar(260) NOT NULL,
        MimeType nvarchar(160) NOT NULL,
        FileSize bigint NOT NULL,
        CreatedAt datetime2(7) NOT NULL CONSTRAINT DF_CustomerTicketAttachments_CreatedAt DEFAULT(SYSUTCDATETIME()),
        IsDeleted bit NOT NULL CONSTRAINT DF_CustomerTicketAttachments_IsDeleted DEFAULT(0),
        DeletedAt datetime2(7) NULL,
        CONSTRAINT CK_CustomerTicketAttachments_Uploader CHECK (
            (UploadedByType = 'customer' AND UploadedByUserId IS NULL)
            OR (UploadedByType = 'operations' AND UploadedByUserId IS NOT NULL)),
        CONSTRAINT CK_CustomerTicketAttachments_Size CHECK (FileSize > 0),
        CONSTRAINT CK_CustomerTicketAttachments_Linked CHECK (MessageId IS NULL OR TicketId IS NOT NULL)
    );
GO
IF OBJECT_ID(N'dbo.CustomerTicketAttachments', N'U') IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTicketAttachments') AND name = N'UX_CustomerTicketAttachments_PublicKey')
        CREATE UNIQUE INDEX UX_CustomerTicketAttachments_PublicKey ON dbo.CustomerTicketAttachments(PublicKey);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTicketAttachments') AND name = N'IX_CustomerTicketAttachments_Ticket')
        CREATE INDEX IX_CustomerTicketAttachments_Ticket ON dbo.CustomerTicketAttachments(TicketId, IsDeleted) INCLUDE (MessageId, IsInternal);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTicketAttachments') AND name = N'IX_CustomerTicketAttachments_Pending')
        CREATE INDEX IX_CustomerTicketAttachments_Pending ON dbo.CustomerTicketAttachments(ProductId, CustomerId, UploadedByType, CreatedAt) WHERE MessageId IS NULL AND IsDeleted = 0;
END
GO
