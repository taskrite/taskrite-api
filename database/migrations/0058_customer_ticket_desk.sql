-- Additive: Customer Ticket desk (assignment + inbox query support).
-- CustomerTicket tables predate the migration catalog and exist only in deployed databases,
-- so every statement is guarded and the script is a no-op where the tables are absent.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH('dbo.CustomerTickets', 'AssignedUserId') IS NULL
        ALTER TABLE dbo.CustomerTickets ADD AssignedUserId int NULL;
    IF COL_LENGTH('dbo.CustomerTickets', 'AssignedAt') IS NULL
        ALTER TABLE dbo.CustomerTickets ADD AssignedAt datetime2(7) NULL;
END
GO
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NOT NULL
   AND COL_LENGTH('dbo.CustomerTickets', 'AssignedUserId') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTickets') AND name = N'IX_CustomerTickets_Desk')
    CREATE INDEX IX_CustomerTickets_Desk
        ON dbo.CustomerTickets(ProductId, IsDeleted, Status, LastMessageAt DESC)
        INCLUDE (CustomerId, Priority, AssignedUserId, UnreadForOperationsCount);
GO
IF OBJECT_ID(N'dbo.CustomerTicketMessages', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTicketMessages') AND name = N'IX_CustomerTicketMessages_Ticket')
    CREATE INDEX IX_CustomerTicketMessages_Ticket
        ON dbo.CustomerTicketMessages(TicketId, IsDeleted, CreatedAt);
GO
