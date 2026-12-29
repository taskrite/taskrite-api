SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Distributed_Rate_Limit_Counters', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Distributed_Rate_Limit_Counters
    (
        KeyHash nvarchar(128) NOT NULL,
        CounterValue int NOT NULL,
        WindowStartedAtUtc datetime2(3) NOT NULL,
        ExpiresAtUtc datetime2(3) NOT NULL,
        UpdatedAtUtc datetime2(3) NOT NULL,
        CONSTRAINT PK_Distributed_Rate_Limit_Counters PRIMARY KEY CLUSTERED (KeyHash),
        CONSTRAINT CK_Distributed_Rate_Limit_Counters_CounterValue CHECK (CounterValue >= 0)
    );
END;

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_Distributed_Rate_Limit_Counters_ExpiresAtUtc'
      AND object_id = OBJECT_ID(N'dbo.Distributed_Rate_Limit_Counters', N'U')
)
BEGIN
    CREATE INDEX IX_Distributed_Rate_Limit_Counters_ExpiresAtUtc
        ON dbo.Distributed_Rate_Limit_Counters(ExpiresAtUtc);
END;

COMMIT TRANSACTION;
