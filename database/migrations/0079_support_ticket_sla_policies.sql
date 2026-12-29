-- Response and resolution targets of support tickets, per product and priority.
-- The table was created by hand before the migration catalog existed; an existing table is left as it is.
-- An empty table means that the product has no targets of its own.
-- Run only through DatabaseMigrator.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.SupportTicketSlaPolicies', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SupportTicketSlaPolicies(
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_SupportTicketSlaPolicies PRIMARY KEY,
        ProductId int NOT NULL,
        Priority nvarchar(30) NOT NULL,
        FirstResponseMinutes int NOT NULL,
        ResolutionMinutes int NOT NULL,
        IsActive bit NOT NULL CONSTRAINT DF_SupportTicketSlaPolicies_IsActive DEFAULT(1),
        CreatedAt datetime2(7) NOT NULL CONSTRAINT DF_SupportTicketSlaPolicies_CreatedAt DEFAULT(SYSUTCDATETIME()),
        UpdatedAt datetime2(7) NULL
    );
    CREATE UNIQUE INDEX UX_SupportTicketSlaPolicies_Product_Priority_Active
        ON dbo.SupportTicketSlaPolicies(ProductId, Priority) WHERE IsActive = 1;
END
GO
