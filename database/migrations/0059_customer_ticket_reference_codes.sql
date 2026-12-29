-- Additive: opaque, non-sequential customer ticket references (e.g. CT-7KQ2-M9XD).
-- Sequential identifiers reveal a company's ticket volume to its customers; the reference code is
-- random (Crockford base32, 40 bits) and the per-product prefix is configurable.
-- CustomerTicket tables predate the migration catalog, so every statement is guarded.
-- Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NOT NULL AND COL_LENGTH('dbo.CustomerTickets', 'PublicCode') IS NULL
    ALTER TABLE dbo.CustomerTickets ADD PublicCode char(8) NULL;
GO
IF OBJECT_ID(N'dbo.CustomerTicketSettings', N'U') IS NULL
    CREATE TABLE dbo.CustomerTicketSettings(
        ProductId int NOT NULL CONSTRAINT PK_CustomerTicketSettings PRIMARY KEY,
        TicketPrefix nvarchar(10) NOT NULL CONSTRAINT DF_CustomerTicketSettings_TicketPrefix DEFAULT(N'CT'),
        UpdatedAt datetime2(7) NOT NULL CONSTRAINT DF_CustomerTicketSettings_UpdatedAt DEFAULT(SYSUTCDATETIME()),
        UpdatedBy int NULL,
        CONSTRAINT CK_CustomerTicketSettings_Prefix CHECK (LEN(TicketPrefix) BETWEEN 2 AND 10 AND TicketPrefix NOT LIKE N'%[^A-Z0-9]%')
    );
GO
-- Backfill existing tickets. Each character draws on its own NEWID(), so values differ per row;
-- the loop below re-rolls the (astronomically unlikely) duplicates before the unique index is created.
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NOT NULL AND COL_LENGTH('dbo.CustomerTickets', 'PublicCode') IS NOT NULL
BEGIN
    DECLARE @a char(32) = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
    DECLARE @guard int = 0;
    WHILE @guard < 20 AND (
        EXISTS (SELECT 1 FROM dbo.CustomerTickets WHERE PublicCode IS NULL)
        OR EXISTS (SELECT PublicCode FROM dbo.CustomerTickets WHERE PublicCode IS NOT NULL GROUP BY PublicCode HAVING COUNT(*) > 1))
    BEGIN
        UPDATE t SET PublicCode = NULL
        FROM dbo.CustomerTickets t
        WHERE t.PublicCode IN (SELECT PublicCode FROM dbo.CustomerTickets WHERE PublicCode IS NOT NULL GROUP BY PublicCode HAVING COUNT(*) > 1)
          AND t.Id <> (SELECT MIN(x.Id) FROM dbo.CustomerTickets x WHERE x.PublicCode = t.PublicCode);

        UPDATE dbo.CustomerTickets
        SET PublicCode =
              SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
            + SUBSTRING(@a, CAST(SUBSTRING(CAST(NEWID() AS binary(16)), 3, 1) AS int) % 32 + 1, 1)
        WHERE PublicCode IS NULL;

        SET @guard += 1;
    END
    IF EXISTS (SELECT 1 FROM dbo.CustomerTickets WHERE PublicCode IS NULL)
        THROW 51059, 'Customer ticket reference backfill did not converge.', 1;
END
GO
IF OBJECT_ID(N'dbo.CustomerTickets', N'U') IS NOT NULL
   AND COL_LENGTH('dbo.CustomerTickets', 'PublicCode') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CustomerTickets') AND name = N'UX_CustomerTickets_PublicCode')
    CREATE UNIQUE INDEX UX_CustomerTickets_PublicCode ON dbo.CustomerTickets(PublicCode) WHERE PublicCode IS NOT NULL;
GO
