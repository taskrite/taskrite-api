-- One payment of a provider belongs to one order. Migration 0002 adds this index only where dbo.Orders already existed,
-- so databases created by the migrator do not have it yet.
SET XACT_ABORT ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Orders_Provider_Reference' AND object_id = OBJECT_ID(N'dbo.Orders'))
    CREATE UNIQUE INDEX UX_Orders_Provider_Reference ON dbo.Orders(ProviderCode, ProviderReference) WHERE ProviderReference IS NOT NULL;
