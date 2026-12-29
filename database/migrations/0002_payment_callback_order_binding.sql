SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Orders', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.Orders', N'ProviderCode') IS NULL
    BEGIN
        ALTER TABLE dbo.Orders ADD ProviderCode NVARCHAR(80) NULL;
    END;

    IF COL_LENGTH(N'dbo.Orders', N'ProviderReference') IS NULL
    BEGIN
        ALTER TABLE dbo.Orders ADD ProviderReference NVARCHAR(200) NULL;
    END;

    IF COL_LENGTH(N'dbo.Orders', N'PaidAtUtc') IS NULL
    BEGIN
        ALTER TABLE dbo.Orders ADD PaidAtUtc DATETIME2(3) NULL;
    END;

    IF COL_LENGTH(N'dbo.Orders', N'UpdatedAt') IS NULL
    BEGIN
        ALTER TABLE dbo.Orders ADD UpdatedAt DATETIME2(3) NULL;
    END;

    IF COL_LENGTH(N'dbo.Orders', N'ProviderCode') IS NOT NULL
       AND COL_LENGTH(N'dbo.Orders', N'ProviderReference') IS NOT NULL
       AND NOT EXISTS (
        SELECT 1
        FROM sys.indexes
        WHERE name = N'UX_Orders_Provider_Reference'
          AND object_id = OBJECT_ID(N'dbo.Orders')
    )
    BEGIN
        EXEC sys.sp_executesql N'
            CREATE UNIQUE INDEX UX_Orders_Provider_Reference
                ON dbo.Orders(ProviderCode, ProviderReference)
                WHERE ProviderReference IS NOT NULL;';
    END;
END;

IF OBJECT_ID(N'dbo.Orders', N'U') IS NOT NULL
   AND OBJECT_ID(N'dbo.PaymentCallbackEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PaymentCallbackEvents
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentCallbackEvents PRIMARY KEY,
        Provider NVARCHAR(80) NOT NULL,
        ProviderEventId NVARCHAR(200) NOT NULL,
        ProviderReference NVARCHAR(200) NOT NULL,
        OrderId UNIQUEIDENTIFIER NULL,
        EventType NVARCHAR(80) NOT NULL,
        Amount DECIMAL(18,2) NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        ReceivedAtUtc DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentCallbackEvents_ReceivedAtUtc DEFAULT (SYSUTCDATETIME()),
        ProcessedAtUtc DATETIME2(3) NULL,
        Result NVARCHAR(40) NOT NULL,
        CONSTRAINT FK_PaymentCallbackEvents_Orders FOREIGN KEY (OrderId) REFERENCES dbo.Orders(Id)
    );

    CREATE UNIQUE INDEX UX_PaymentCallbackEvents_Provider_Event
        ON dbo.PaymentCallbackEvents(Provider, ProviderEventId);

    CREATE INDEX IX_PaymentCallbackEvents_Order
        ON dbo.PaymentCallbackEvents(OrderId, ReceivedAtUtc DESC);
END;

COMMIT TRANSACTION;
