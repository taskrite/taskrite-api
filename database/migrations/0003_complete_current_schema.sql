SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Accounts', N'BillingCurrency') IS NULL
BEGIN
    ALTER TABLE dbo.Accounts
    ADD BillingCurrency NVARCHAR(8) NOT NULL
        CONSTRAINT DF_Accounts_BillingCurrency DEFAULT (N'TRY');
END;

IF COL_LENGTH(N'dbo.Product_User_Permissions', N'Created_By') IS NULL
BEGIN
    ALTER TABLE dbo.Product_User_Permissions ADD Created_By INT NULL;
END;

IF COL_LENGTH(N'dbo.Product_User_Permissions', N'Updated_By') IS NULL
BEGIN
    ALTER TABLE dbo.Product_User_Permissions ADD Updated_By INT NULL;
END;

IF OBJECT_ID(N'dbo.Plans', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Plans
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Plans PRIMARY KEY,
        Code NVARCHAR(64) NOT NULL,
        Name NVARCHAR(120) NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_Plans_IsActive DEFAULT (1),
        PriceMonthlyDecimal DECIMAL(18,2) NOT NULL CONSTRAINT DF_Plans_PriceMonthly DEFAULT (0),
        Currency NVARCHAR(8) NOT NULL CONSTRAINT DF_Plans_Currency DEFAULT (N'TRY'),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_Plans_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UX_Plans_Code UNIQUE (Code)
    );
END;

IF OBJECT_ID(N'dbo.PlanFeatures', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlanFeatures
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PlanFeatures PRIMARY KEY,
        PlanId INT NOT NULL,
        FeatureKey NVARCHAR(120) NOT NULL,
        IsEnabled BIT NOT NULL CONSTRAINT DF_PlanFeatures_IsEnabled DEFAULT (1),
        LimitValue INT NULL,
        CONSTRAINT FK_PlanFeatures_Plans FOREIGN KEY (PlanId) REFERENCES dbo.Plans(Id),
        CONSTRAINT UX_PlanFeatures_Plan_Feature UNIQUE (PlanId, FeatureKey)
    );
END;

IF OBJECT_ID(N'dbo.PlanPrices', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlanPrices
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PlanPrices PRIMARY KEY,
        PlanId INT NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        Amount DECIMAL(18,2) NOT NULL,
        BillingPeriod NVARCHAR(24) NOT NULL CONSTRAINT DF_PlanPrices_BillingPeriod DEFAULT (N'Monthly'),
        IsActive BIT NOT NULL CONSTRAINT DF_PlanPrices_IsActive DEFAULT (1),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_PlanPrices_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CONSTRAINT FK_PlanPrices_Plans FOREIGN KEY (PlanId) REFERENCES dbo.Plans(Id),
        CONSTRAINT CK_PlanPrices_Amount CHECK (Amount >= 0),
        CONSTRAINT UX_PlanPrices_Plan_Currency_Period UNIQUE (PlanId, Currency, BillingPeriod)
    );
END;

IF OBJECT_ID(N'dbo.Subscriptions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Subscriptions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Subscriptions PRIMARY KEY,
        AccountId INT NOT NULL,
        PlanId INT NOT NULL,
        Status NVARCHAR(32) NOT NULL CONSTRAINT DF_Subscriptions_Status DEFAULT (N'active'),
        CurrentPeriodStart DATETIME2(0) NOT NULL CONSTRAINT DF_Subscriptions_CurrentPeriodStart DEFAULT SYSUTCDATETIME(),
        CurrentPeriodEnd DATETIME2(0) NULL,
        ExternalProvider NVARCHAR(64) NULL,
        ExternalCustomerId NVARCHAR(200) NULL,
        ExternalSubscriptionId NVARCHAR(200) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_Subscriptions_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CONSTRAINT FK_Subscriptions_Accounts FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id),
        CONSTRAINT FK_Subscriptions_Plans FOREIGN KEY (PlanId) REFERENCES dbo.Plans(Id)
    );
END;

IF OBJECT_ID(N'dbo.SubscriptionEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SubscriptionEvents
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SubscriptionEvents PRIMARY KEY,
        SubscriptionId INT NULL,
        AccountId INT NOT NULL,
        EventType NVARCHAR(120) NOT NULL,
        PayloadJson NVARCHAR(MAX) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_SubscriptionEvents_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_SubscriptionEvents_Accounts FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id),
        CONSTRAINT FK_SubscriptionEvents_Subscriptions FOREIGN KEY (SubscriptionId) REFERENCES dbo.Subscriptions(Id)
    );
END;

IF OBJECT_ID(N'dbo.BillingPayments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BillingPayments
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BillingPayments PRIMARY KEY,
        AccountId INT NOT NULL,
        PlanId INT NULL,
        PaymentDate DATETIME2(0) NOT NULL CONSTRAINT DF_BillingPayments_PaymentDate DEFAULT SYSUTCDATETIME(),
        PlanName NVARCHAR(120) NOT NULL,
        BillingPeriod NVARCHAR(24) NOT NULL CONSTRAINT DF_BillingPayments_BillingPeriod DEFAULT (N'Monthly'),
        Amount DECIMAL(18,2) NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        Status NVARCHAR(24) NOT NULL,
        ProviderReference NVARCHAR(200) NULL,
        InvoiceId NVARCHAR(120) NULL,
        InvoiceAvailable BIT NOT NULL CONSTRAINT DF_BillingPayments_InvoiceAvailable DEFAULT (0),
        InvoiceUrl NVARCHAR(1000) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_BillingPayments_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_BillingPayments_Accounts FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id),
        CONSTRAINT FK_BillingPayments_Plans FOREIGN KEY (PlanId) REFERENCES dbo.Plans(Id),
        CONSTRAINT CK_BillingPayments_Amount CHECK (Amount >= 0),
        CONSTRAINT CK_BillingPayments_Status CHECK (Status IN (N'paid', N'pending', N'failed', N'refunded'))
    );

    CREATE INDEX IX_BillingPayments_Account_Date
        ON dbo.BillingPayments(AccountId, PaymentDate DESC, Id DESC);
END;

IF OBJECT_ID(N'dbo.Messages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Messages
    (
        Message_ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Messages PRIMARY KEY,
        User_ID INT NOT NULL,
        Title NVARCHAR(240) NOT NULL,
        Content NVARCHAR(MAX) NOT NULL,
        Category NVARCHAR(80) NOT NULL CONSTRAINT DF_Messages_Category DEFAULT (N'notification'),
        Is_Read BIT NOT NULL CONSTRAINT DF_Messages_Is_Read DEFAULT (0),
        Created_Date DATETIME2(0) NOT NULL CONSTRAINT DF_Messages_Created_Date DEFAULT SYSUTCDATETIME(),
        Read_Date DATETIME2(0) NULL,
        Action_URL NVARCHAR(1000) NULL,
        Icon NVARCHAR(80) NULL
    );

    CREATE INDEX IX_Messages_User_Read_Date
        ON dbo.Messages(User_ID, Is_Read, Created_Date DESC);
END;

IF OBJECT_ID(N'dbo.CDN_Files', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CDN_Files
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CDN_Files PRIMARY KEY,
        Product_ID INT NOT NULL,
        Uploaded_By INT NOT NULL,
        Module NVARCHAR(80) NULL,
        Entity_ID INT NULL,
        Original_Name NVARCHAR(260) NOT NULL,
        Stored_Name NVARCHAR(260) NOT NULL,
        File_Path NVARCHAR(1000) NOT NULL,
        Mime_Type NVARCHAR(160) NULL,
        File_Size BIGINT NOT NULL,
        Upload_Date DATETIME2(0) NOT NULL CONSTRAINT DF_CDN_Files_Upload_Date DEFAULT SYSUTCDATETIME(),
        Is_Deleted BIT NOT NULL CONSTRAINT DF_CDN_Files_Is_Deleted DEFAULT (0),
        Deleted_By INT NULL,
        Deleted_At DATETIME2(0) NULL
    );

    CREATE INDEX IX_CDN_Files_Product_Module_Entity
        ON dbo.CDN_Files(Product_ID, Module, Entity_ID, Is_Deleted, Upload_Date DESC);
END;

IF OBJECT_ID(N'dbo.BillingProfiles', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BillingProfiles
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BillingProfiles PRIMARY KEY,
        AccountId INT NOT NULL,
        ProfileName NVARCHAR(160) NOT NULL,
        BillingType NVARCHAR(32) NOT NULL,
        BusinessEntityType NVARCHAR(32) NULL,
        FirstName NVARCHAR(120) NULL,
        LastName NVARCHAR(120) NULL,
        CompanyName NVARCHAR(240) NULL,
        TaxOffice NVARCHAR(160) NULL,
        TaxNumberType NVARCHAR(16) NULL,
        TaxNumberEncrypted VARBINARY(MAX) NULL,
        TaxNumberNonce VARBINARY(12) NULL,
        TaxNumberAuthTag VARBINARY(16) NULL,
        TaxNumberLookupHash VARBINARY(32) NULL,
        TaxNumberLast4 NVARCHAR(4) NULL,
        EncryptionKeyId NVARCHAR(80) NULL,
        Email NVARCHAR(254) NOT NULL,
        Phone NVARCHAR(40) NULL,
        CountryCode NVARCHAR(8) NOT NULL,
        City NVARCHAR(120) NOT NULL,
        District NVARCHAR(120) NULL,
        AddressLine1 NVARCHAR(360) NOT NULL,
        AddressLine2 NVARCHAR(360) NULL,
        PostalCode NVARCHAR(32) NULL,
        IsDefault BIT NOT NULL CONSTRAINT DF_BillingProfiles_IsDefault DEFAULT (0),
        IsDeleted BIT NOT NULL CONSTRAINT DF_BillingProfiles_IsDeleted DEFAULT (0),
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_BillingProfiles_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(3) NULL,
        DeletedAt DATETIME2(3) NULL,
        CONSTRAINT CK_BillingProfiles_BillingType CHECK (BillingType IN (N'individual', N'business')),
        CONSTRAINT CK_BillingProfiles_BusinessEntityType CHECK (BusinessEntityType IS NULL OR BusinessEntityType IN (N'real_person', N'legal_entity')),
        CONSTRAINT CK_BillingProfiles_TaxNumberType CHECK (TaxNumberType IS NULL OR TaxNumberType IN (N'tckn', N'vkn'))
    );

    CREATE UNIQUE INDEX UX_BillingProfiles_Default
        ON dbo.BillingProfiles(AccountId) WHERE IsDefault = 1 AND IsDeleted = 0;
    CREATE INDEX IX_BillingProfiles_Account_Active
        ON dbo.BillingProfiles(AccountId, IsDeleted, CreatedAt DESC);
    CREATE INDEX IX_BillingProfiles_TaxLookup
        ON dbo.BillingProfiles(AccountId, TaxNumberType, TaxNumberLookupHash) WHERE IsDeleted = 0 AND TaxNumberLookupHash IS NOT NULL;
END;

IF OBJECT_ID(N'dbo.CheckoutSessions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CheckoutSessions
    (
        Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_CheckoutSessions PRIMARY KEY,
        AccountId INT NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        Status NVARCHAR(32) NOT NULL,
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_CheckoutSessions_CreatedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAt DATETIME2(3) NOT NULL,
        UpdatedAt DATETIME2(3) NULL,
        CONSTRAINT CK_CheckoutSessions_Status CHECK (Status IN (N'open', N'expired', N'ordered', N'cancelled'))
    );

    CREATE INDEX IX_CheckoutSessions_Account_Status
        ON dbo.CheckoutSessions(AccountId, Status, ExpiresAt);
END;

IF OBJECT_ID(N'dbo.CartItems', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CartItems
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CartItems PRIMARY KEY,
        CartId UNIQUEIDENTIFIER NOT NULL,
        PlanId INT NULL,
        PlanCode NVARCHAR(80) NOT NULL,
        BillingInterval NVARCHAR(16) NOT NULL,
        Quantity INT NOT NULL CONSTRAINT DF_CartItems_Quantity DEFAULT (1),
        ApplicableOptions NVARCHAR(MAX) NULL,
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_CartItems_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(3) NULL,
        CONSTRAINT FK_CartItems_CheckoutSessions FOREIGN KEY (CartId) REFERENCES dbo.CheckoutSessions(Id),
        CONSTRAINT CK_CartItems_BillingInterval CHECK (BillingInterval IN (N'monthly', N'yearly')),
        CONSTRAINT CK_CartItems_Quantity CHECK (Quantity > 0)
    );

    CREATE INDEX IX_CartItems_CartId ON dbo.CartItems(CartId);
END;

IF OBJECT_ID(N'dbo.Orders', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Orders
    (
        Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Orders PRIMARY KEY,
        AccountId INT NOT NULL,
        CartId UNIQUEIDENTIFIER NULL,
        OrderNumber NVARCHAR(40) NOT NULL,
        Status NVARCHAR(32) NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        Subtotal DECIMAL(18,2) NOT NULL,
        DiscountTotal DECIMAL(18,2) NOT NULL,
        TaxTotal DECIMAL(18,2) NOT NULL,
        GrandTotal DECIMAL(18,2) NOT NULL,
        BillingProfileId BIGINT NOT NULL,
        ProviderCode NVARCHAR(80) NULL,
        ProviderReference NVARCHAR(200) NULL,
        IdempotencyKey NVARCHAR(120) NOT NULL,
        PaidAtUtc DATETIME2(3) NULL,
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_Orders_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(3) NULL,
        CONSTRAINT FK_Orders_BillingProfiles FOREIGN KEY (BillingProfileId) REFERENCES dbo.BillingProfiles(Id),
        CONSTRAINT CK_Orders_Status CHECK (Status IN (N'draft', N'pending_payment', N'payment_prepared', N'paid', N'cancelled', N'expired'))
    );

    CREATE UNIQUE INDEX UX_Orders_OrderNumber ON dbo.Orders(OrderNumber);
    CREATE UNIQUE INDEX UX_Orders_Idempotency ON dbo.Orders(AccountId, IdempotencyKey);
    CREATE INDEX IX_Orders_Account_Status ON dbo.Orders(AccountId, Status, CreatedAt DESC);
END;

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

IF OBJECT_ID(N'dbo.OrderItems', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OrderItems
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrderItems PRIMARY KEY,
        OrderId UNIQUEIDENTIFIER NOT NULL,
        ItemName NVARCHAR(200) NOT NULL,
        PlanId INT NULL,
        PlanCode NVARCHAR(80) NULL,
        BillingInterval NVARCHAR(16) NULL,
        Quantity INT NOT NULL,
        UnitPrice DECIMAL(18,2) NOT NULL,
        Subtotal DECIMAL(18,2) NOT NULL,
        TaxTotal DECIMAL(18,2) NOT NULL,
        Total DECIMAL(18,2) NOT NULL,
        SnapshotJson NVARCHAR(MAX) NULL,
        CONSTRAINT FK_OrderItems_Orders FOREIGN KEY (OrderId) REFERENCES dbo.Orders(Id)
    );

    CREATE INDEX IX_OrderItems_OrderId ON dbo.OrderItems(OrderId);
END;

IF OBJECT_ID(N'dbo.OrderBillingSnapshots', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OrderBillingSnapshots
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrderBillingSnapshots PRIMARY KEY,
        OrderId UNIQUEIDENTIFIER NOT NULL,
        BillingType NVARCHAR(32) NOT NULL,
        BusinessEntityType NVARCHAR(32) NULL,
        RecipientName NVARCHAR(260) NOT NULL,
        TaxOffice NVARCHAR(160) NULL,
        TaxNumberType NVARCHAR(16) NULL,
        TaxNumberEncrypted VARBINARY(MAX) NULL,
        TaxNumberNonce VARBINARY(12) NULL,
        TaxNumberAuthTag VARBINARY(16) NULL,
        TaxNumberLookupHash VARBINARY(32) NULL,
        TaxNumberLast4 NVARCHAR(4) NULL,
        EncryptionKeyId NVARCHAR(80) NULL,
        Email NVARCHAR(254) NOT NULL,
        Phone NVARCHAR(40) NULL,
        CountryCode NVARCHAR(8) NOT NULL,
        City NVARCHAR(120) NOT NULL,
        District NVARCHAR(120) NULL,
        AddressLine1 NVARCHAR(360) NOT NULL,
        AddressLine2 NVARCHAR(360) NULL,
        PostalCode NVARCHAR(32) NULL,
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_OrderBillingSnapshots_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_OrderBillingSnapshots_Orders FOREIGN KEY (OrderId) REFERENCES dbo.Orders(Id)
    );

    CREATE UNIQUE INDEX UX_OrderBillingSnapshots_OrderId ON dbo.OrderBillingSnapshots(OrderId);
END;

IF OBJECT_ID(N'dbo.PaymentProviders', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PaymentProviders
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentProviders PRIMARY KEY,
        Code NVARCHAR(80) NOT NULL,
        DisplayName NVARCHAR(160) NOT NULL,
        Description NVARCHAR(400) NULL,
        IsEnabled BIT NOT NULL CONSTRAINT DF_PaymentProviders_IsEnabled DEFAULT (0),
        IsConfigured BIT NOT NULL CONSTRAINT DF_PaymentProviders_IsConfigured DEFAULT (0),
        SupportedCurrencies NVARCHAR(240) NULL,
        SupportedPaymentMethods NVARCHAR(360) NULL,
        SortOrder INT NOT NULL CONSTRAINT DF_PaymentProviders_SortOrder DEFAULT (100),
        CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentProviders_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(3) NULL
    );

    CREATE UNIQUE INDEX UX_PaymentProviders_Code ON dbo.PaymentProviders(Code);
END;

IF COL_LENGTH(N'dbo.PaymentProviders', N'Description') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentProviders ADD Description NVARCHAR(400) NULL;
END;

IF OBJECT_ID(N'dbo.PaymentCallbackEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PaymentCallbackEvents
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentCallbackEvents PRIMARY KEY,
        Provider NVARCHAR(80) NOT NULL,
        ProviderEventId NVARCHAR(200) NOT NULL,
        ProviderReference NVARCHAR(200) NOT NULL,
        OrderId UNIQUEIDENTIFIER NOT NULL,
        EventType NVARCHAR(80) NOT NULL,
        Amount DECIMAL(18,2) NOT NULL,
        Currency NVARCHAR(8) NOT NULL,
        Result NVARCHAR(40) NOT NULL,
        ReceivedAtUtc DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentCallbackEvents_ReceivedAtUtc DEFAULT SYSUTCDATETIME(),
        ProcessedAtUtc DATETIME2(3) NULL,
        CONSTRAINT FK_PaymentCallbackEvents_Orders FOREIGN KEY (OrderId) REFERENCES dbo.Orders(Id)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_PaymentCallbackEvents_Provider_Event' AND object_id = OBJECT_ID(N'dbo.PaymentCallbackEvents'))
BEGIN
    CREATE UNIQUE INDEX UX_PaymentCallbackEvents_Provider_Event
        ON dbo.PaymentCallbackEvents(Provider, ProviderEventId);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PaymentCallbackEvents_OrderId' AND object_id = OBJECT_ID(N'dbo.PaymentCallbackEvents'))
BEGIN
    CREATE INDEX IX_PaymentCallbackEvents_OrderId
        ON dbo.PaymentCallbackEvents(OrderId);
END;

IF NOT EXISTS (SELECT 1 FROM dbo.Plans WHERE Code = N'free')
BEGIN
    INSERT INTO dbo.Plans(Code, Name, PriceMonthlyDecimal, Currency)
    VALUES (N'free', N'Free', 0, N'TRY');
END;

IF NOT EXISTS (SELECT 1 FROM dbo.Plans WHERE Code = N'premium')
BEGIN
    INSERT INTO dbo.Plans(Code, Name, PriceMonthlyDecimal, Currency)
    VALUES (N'premium', N'Premium', 199, N'TRY');
END;

DECLARE @FreePlanId INT = (SELECT TOP 1 Id FROM dbo.Plans WHERE Code = N'free');
DECLARE @PremiumPlanId INT = (SELECT TOP 1 Id FROM dbo.Plans WHERE Code = N'premium');

MERGE dbo.PlanFeatures AS target
USING (VALUES
    (@FreePlanId, N'Core', 1, NULL),
    (@FreePlanId, N'MaxProducts', 1, 3),
    (@FreePlanId, N'MaxUsers', 1, 5),
    (@FreePlanId, N'MaxDepartments', 1, 10),
    (@FreePlanId, N'StorageMb', 1, 512),
    (@FreePlanId, N'MaxUploadFileMb', 1, 10),
    (@FreePlanId, N'Api_Tester', 0, NULL),
    (@FreePlanId, N'Customer_Ticket', 0, NULL),
    (@FreePlanId, N'Webhook', 0, NULL),
    (@PremiumPlanId, N'Core', 1, NULL),
    (@PremiumPlanId, N'MaxProducts', 1, 10),
    (@PremiumPlanId, N'MaxUsers', 1, 15),
    (@PremiumPlanId, N'MaxDepartments', 1, 20),
    (@PremiumPlanId, N'StorageMb', 1, 10240),
    (@PremiumPlanId, N'MaxUploadFileMb', 1, 50),
    (@PremiumPlanId, N'Api_Tester', 0, NULL),
    (@PremiumPlanId, N'Customer_Ticket', 1, NULL),
    (@PremiumPlanId, N'Webhook', 1, NULL)
) AS source (PlanId, FeatureKey, IsEnabled, LimitValue)
ON target.PlanId = source.PlanId AND target.FeatureKey = source.FeatureKey
WHEN MATCHED THEN
    UPDATE SET IsEnabled = source.IsEnabled, LimitValue = source.LimitValue
WHEN NOT MATCHED THEN
    INSERT (PlanId, FeatureKey, IsEnabled, LimitValue)
    VALUES (source.PlanId, source.FeatureKey, source.IsEnabled, source.LimitValue);

MERGE dbo.PlanPrices AS target
USING (VALUES
    (@FreePlanId, N'TRY', CAST(0 AS DECIMAL(18,2)), N'Monthly', CAST(1 AS BIT)),
    (@FreePlanId, N'USD', CAST(0 AS DECIMAL(18,2)), N'Monthly', CAST(1 AS BIT)),
    (@PremiumPlanId, N'TRY', CAST(199 AS DECIMAL(18,2)), N'Monthly', CAST(1 AS BIT)),
    (@PremiumPlanId, N'USD', CAST(5 AS DECIMAL(18,2)), N'Monthly', CAST(1 AS BIT))
) AS source (PlanId, Currency, Amount, BillingPeriod, IsActive)
ON target.PlanId = source.PlanId AND target.Currency = source.Currency AND target.BillingPeriod = source.BillingPeriod
WHEN MATCHED THEN
    UPDATE SET Amount = source.Amount, IsActive = source.IsActive, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (PlanId, Currency, Amount, BillingPeriod, IsActive)
    VALUES (source.PlanId, source.Currency, source.Amount, source.BillingPeriod, source.IsActive);

IF NOT EXISTS (SELECT 1 FROM dbo.PaymentProviders WHERE Code = N'manual_pending')
BEGIN
    INSERT INTO dbo.PaymentProviders(Code, DisplayName, Description, IsEnabled, IsConfigured, SupportedCurrencies, SupportedPaymentMethods, SortOrder)
    VALUES (N'manual_pending', N'Manual pending order', N'Disabled placeholder. Does not initiate real payment.', 0, 0, N'USD,TRY', N'Pending order only', 1000);
END;

IF OBJECT_ID(N'dbo.Orders', N'U') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.Orders is missing.', 1;
IF OBJECT_ID(N'dbo.OrderItems', N'U') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.OrderItems is missing.', 1;
IF OBJECT_ID(N'dbo.PaymentCallbackEvents', N'U') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.PaymentCallbackEvents is missing.', 1;
IF COL_LENGTH(N'dbo.Orders', N'ProviderCode') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.Orders.ProviderCode is missing.', 1;
IF COL_LENGTH(N'dbo.Orders', N'ProviderReference') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.Orders.ProviderReference is missing.', 1;
IF COL_LENGTH(N'dbo.Orders', N'PaidAtUtc') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.Orders.PaidAtUtc is missing.', 1;
IF COL_LENGTH(N'dbo.Orders', N'UpdatedAt') IS NULL
    THROW 51000, 'Canonical schema contract failed: dbo.Orders.UpdatedAt is missing.', 1;

COMMIT TRANSACTION;
