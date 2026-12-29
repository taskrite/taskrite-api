SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Tasks', 'DeletedAt') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD DeletedAt DATETIME2(0) NULL;
END;

IF COL_LENGTH('dbo.Tasks', 'DeletedBy') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD DeletedBy INT NULL;
END;

IF OBJECT_ID('dbo.WebhookSubscriptions', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WebhookSubscriptions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_WebhookSubscriptions PRIMARY KEY,
        ProductId INT NOT NULL,
        Name NVARCHAR(200) NOT NULL,
        EventType NVARCHAR(100) NOT NULL,
        Url NVARCHAR(2000) NOT NULL,
        HttpMethod NVARCHAR(16) NOT NULL CONSTRAINT DF_WebhookSubscriptions_HttpMethod DEFAULT N'POST',
        HeadersJson NVARCHAR(MAX) NULL,
        BodyTemplate NVARCHAR(MAX) NULL,
        Secret NVARCHAR(MAX) NULL,
        DestinationType NVARCHAR(50) NULL,
        MessageMode NVARCHAR(50) NULL,
        MinimumPriority NVARCHAR(50) NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_WebhookSubscriptions_IsActive DEFAULT 1,
        IsDeleted BIT NOT NULL CONSTRAINT DF_WebhookSubscriptions_IsDeleted DEFAULT 0,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_WebhookSubscriptions_CreatedAt DEFAULT SYSUTCDATETIME(),
        CreatedBy INT NULL,
        UpdatedAt DATETIME2(0) NULL,
        UpdatedBy INT NULL,
        DeletedAt DATETIME2(0) NULL,
        DeletedBy INT NULL
    );
END;

IF OBJECT_ID('dbo.WebhookDeliveries', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WebhookDeliveries
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_WebhookDeliveries PRIMARY KEY,
        WebhookId INT NOT NULL,
        ProductId INT NOT NULL,
        EventType NVARCHAR(100) NOT NULL,
        RequestBody NVARCHAR(MAX) NULL,
        ResponseStatusCode INT NULL,
        ResponseBody NVARCHAR(MAX) NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        DurationMs INT NULL,
        AttemptCount INT NULL,
        Status NVARCHAR(50) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_WebhookDeliveries_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WebhookSubscriptions_Product_Event' AND object_id = OBJECT_ID('dbo.WebhookSubscriptions'))
BEGIN
    CREATE INDEX IX_WebhookSubscriptions_Product_Event
        ON dbo.WebhookSubscriptions(ProductId, EventType, IsActive, IsDeleted);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WebhookDeliveries_Webhook_Created' AND object_id = OBJECT_ID('dbo.WebhookDeliveries'))
BEGIN
    CREATE INDEX IX_WebhookDeliveries_Webhook_Created
        ON dbo.WebhookDeliveries(WebhookId, CreatedAt DESC);
END;

COMMIT TRANSACTION;
