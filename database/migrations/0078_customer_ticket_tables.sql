-- Customer support portal: customers, tickets and messages.
-- These tables were created by hand before the migration catalog existed, so a new installation had none of
-- them, and 0058 and 0059 skipped their additions. On a new database this creates the tables in their current
-- shape, including the columns and indexes of 0058 and 0059. Existing tables are left as they are.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.CustomerTicketCustomers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CustomerTicketCustomers(
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CustomerTicketCustomers PRIMARY KEY,
        ProductId int NOT NULL,
        CompanyName nvarchar(200) NOT NULL,
        ContactName nvarchar(150) NOT NULL,
        ContactEmail nvarchar(200) NOT NULL,
        ContactPhone nvarchar(50) NULL,
        Notes nvarchar(max) NULL,
        AccessKeyHash nvarchar(128) NOT NULL,
        IsActive bit NOT NULL CONSTRAINT DF_CustomerTicketCustomers_IsActive DEFAULT(1),
        LastPortalSeenAt datetime NULL,
        CreatedAt datetime NOT NULL CONSTRAINT DF_CustomerTicketCustomers_CreatedAt DEFAULT(GETDATE()),
        UpdatedAt datetime NOT NULL CONSTRAINT DF_CustomerTicketCustomers_UpdatedAt DEFAULT(GETDATE()),
        CreatedBy int NULL,
        UpdatedBy int NULL,
        IsDeleted bit NOT NULL CONSTRAINT DF_CustomerTicketCustomers_IsDeleted DEFAULT(0)
    );
    CREATE INDEX IX_CustomerTicketCustomers_ProductId ON dbo.CustomerTicketCustomers(ProductId, IsDeleted, IsActive);
    CREATE UNIQUE INDEX UX_CustomerTicketCustomers_AccessKeyHash ON dbo.CustomerTicketCustomers(AccessKeyHash) WHERE IsDeleted = 0;
END
GO
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CustomerTickets(
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CustomerTickets PRIMARY KEY,
        ProductId int NOT NULL,
        CustomerId int NOT NULL CONSTRAINT FK_CustomerTickets_Customer REFERENCES dbo.CustomerTicketCustomers(Id),
        Subject nvarchar(250) NOT NULL,
        Description nvarchar(max) NOT NULL,
        Status nvarchar(40) NOT NULL CONSTRAINT DF_CustomerTickets_Status DEFAULT(N'open'),
        Priority nvarchar(20) NOT NULL CONSTRAINT DF_CustomerTickets_Priority DEFAULT(N'medium'),
        LastMessageAt datetime NULL,
        UnreadForOperationsCount int NOT NULL CONSTRAINT DF_CustomerTickets_UnreadOps DEFAULT(0),
        UnreadForCustomerCount int NOT NULL CONSTRAINT DF_CustomerTickets_UnreadCustomer DEFAULT(0),
        CreatedByType nvarchar(20) NOT NULL CONSTRAINT DF_CustomerTickets_CreatedByType DEFAULT(N'customer'),
        ClosedAt datetime NULL,
        CreatedAt datetime NOT NULL CONSTRAINT DF_CustomerTickets_CreatedAt DEFAULT(GETDATE()),
        UpdatedAt datetime NOT NULL CONSTRAINT DF_CustomerTickets_UpdatedAt DEFAULT(GETDATE()),
        UpdatedBy int NULL,
        IsDeleted bit NOT NULL CONSTRAINT DF_CustomerTickets_IsDeleted DEFAULT(0),
        AssignedUserId int NULL,
        AssignedAt datetime2(7) NULL,
        PublicCode char(8) NULL
    );
    CREATE INDEX IX_CustomerTickets_CustomerId ON dbo.CustomerTickets(CustomerId, IsDeleted, UpdatedAt DESC);
    CREATE INDEX IX_CustomerTickets_ProductId_Status ON dbo.CustomerTickets(ProductId, Status, IsDeleted, LastMessageAt DESC);
    CREATE INDEX IX_CustomerTickets_Desk ON dbo.CustomerTickets(ProductId, IsDeleted, Status, LastMessageAt DESC)
        INCLUDE (CustomerId, Priority, AssignedUserId, UnreadForOperationsCount);
    CREATE UNIQUE INDEX UX_CustomerTickets_PublicCode ON dbo.CustomerTickets(PublicCode) WHERE PublicCode IS NOT NULL;
END
GO
IF OBJECT_ID(N'dbo.CustomerTicketMessages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CustomerTicketMessages(
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CustomerTicketMessages PRIMARY KEY,
        TicketId int NOT NULL CONSTRAINT FK_CustomerTicketMessages_Ticket REFERENCES dbo.CustomerTickets(Id),
        SenderType nvarchar(20) NOT NULL,
        SenderName nvarchar(150) NOT NULL,
        SenderEmail nvarchar(200) NULL,
        MessageBody nvarchar(max) NOT NULL,
        IsInternal bit NOT NULL CONSTRAINT DF_CustomerTicketMessages_IsInternal DEFAULT(0),
        CreatedAt datetime NOT NULL CONSTRAINT DF_CustomerTicketMessages_CreatedAt DEFAULT(GETDATE()),
        CreatedBy int NULL,
        IsDeleted bit NOT NULL CONSTRAINT DF_CustomerTicketMessages_IsDeleted DEFAULT(0)
    );
    CREATE INDEX IX_CustomerTicketMessages_Ticket ON dbo.CustomerTicketMessages(TicketId, IsDeleted, CreatedAt);
END
GO
