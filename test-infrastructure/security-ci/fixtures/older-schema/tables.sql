-- TEST FIXTURE ONLY. Source: received metadata. No migration files are executed.
SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;
CREATE TABLE dbo.[Accounts] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [Name] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [Slug] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [OwnerUserId] int NULL,
 [DeploymentType] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [Status] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NULL,
 [BillingCurrency] nvarchar(8) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[AccountUsers] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [AccountId] int NOT NULL,
 [UserId] int NOT NULL,
 [Role] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NULL
);
CREATE TABLE dbo.[Department_Users] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Department_ID] int NOT NULL,
 [User_ID] int NOT NULL,
 [Role] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [Joined_Date] datetime NULL,
 [Is_Deleted] bit NULL,
 [Is_Primary] bit NOT NULL
);
CREATE TABLE dbo.[Departments] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Created_Date] datetime NULL,
 [Updated_Date] datetime NULL,
 [Created_By] int NULL,
 [Is_Deleted] bit NULL,
 [Email] nvarchar(256) COLLATE Turkish_CI_AS NULL,
 [Code] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [Sort_Order] int NOT NULL,
 [Updated_By] int NULL,
 [Category_ID] int NULL
);
CREATE TABLE dbo.[Product_User_Permissions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [User_ID] int NOT NULL,
 [Can_Delete_Tasks] bit NOT NULL,
 [Created_By] int NULL,
 [Created_At] datetime2(0) NOT NULL,
 [Updated_By] int NULL,
 [Updated_At] datetime2(0) NULL,
 [Can_Manage_Sprints] bit NOT NULL,
 [Can_Edit_Other_Tasks] bit NOT NULL,
 [Can_Access_Delivery_Control] bit NOT NULL,
 [Can_Assign_Support_Tickets] bit NOT NULL
);
CREATE TABLE dbo.[Product_Users] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [User_ID] int NOT NULL,
 [IS_DELETED] bit NULL,
 [Updated_Date] datetime NULL,
 [Role] varchar(50) COLLATE Turkish_CI_AS NULL,
 [RoleId] int NOT NULL,
 [Status] int NOT NULL
);
CREATE TABLE dbo.[ProductRoles] (
 [Id] int NOT NULL,
 [Key] nvarchar(64) COLLATE Turkish_CI_AS NOT NULL,
 [Name] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [CanManageMembers] bit NOT NULL,
 [CanAccessDeliveryControl] bit NOT NULL,
 [CanAccessBilling] bit NOT NULL,
 [SortOrder] int NOT NULL,
 [IsActive] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NULL
);
CREATE TABLE dbo.[Products] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Name] varchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Owner_User_ID] int NULL,
 [Manager_User_ID] int NULL,
 [Status] bit NULL,
 [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [AccountId] int NULL,
 [ProductImageUrl] nvarchar(max) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Login_OTP_Tokens] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [User_ID] int NOT NULL,
 [Code] varchar(6) COLLATE Turkish_CI_AS NOT NULL,
 [Temp_Token] varchar(64) COLLATE Turkish_CI_AS NOT NULL,
 [Created_At] datetime NOT NULL,
 [Expires_At] datetime NOT NULL,
 [Is_Used] bit NOT NULL
);
CREATE TABLE dbo.[Password_Reset_Tokens] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [User_ID] int NOT NULL,
 [Email] nvarchar(256) COLLATE Turkish_CI_AS NOT NULL,
 [Code] varchar(6) COLLATE Turkish_CI_AS NOT NULL,
 [Reset_Token] varchar(128) COLLATE Turkish_CI_AS NULL,
 [Created_At] datetime NOT NULL,
 [Expires_At] datetime NOT NULL,
 [Is_Code_Used] bit NOT NULL,
 [Is_Reset_Used] bit NOT NULL
);
CREATE TABLE dbo.[RefreshTokens] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [UserId] int NOT NULL,
 [Token] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [ExpiresAt] datetime NOT NULL,
 [CreatedAt] datetime NULL,
 [IsRevoked] bit NULL,
 [RevokedAt] datetime NULL,
 [CreatedByIp] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [AuthSessionId] uniqueidentifier NULL,
 [AuthSecurityVersion] bigint NOT NULL
);
CREATE TABLE dbo.[Smtp_Settings] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Host] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Port] int NOT NULL,
 [Username] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Password] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [Enable_Ssl] bit NOT NULL,
 [From_Email] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [From_Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Is_Active] bit NOT NULL,
 [Is_Deleted] bit NOT NULL,
 [Created_By] int NULL,
 [Created_At] datetime NOT NULL,
 [Updated_By] int NULL,
 [Updated_At] datetime NULL
);
CREATE TABLE dbo.[System_Admin_RefreshTokens] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [AdminUserId] int NOT NULL,
 [TokenHash] char(64) COLLATE Turkish_CI_AS NOT NULL,
 [ExpiresAtUtc] datetime2(3) NOT NULL,
 [CreatedAtUtc] datetime2(3) NOT NULL,
 [CreatedByIp] nvarchar(64) COLLATE Turkish_CI_AS NULL,
 [IsRevoked] bit NOT NULL,
 [RevokedAtUtc] datetime2(3) NULL,
 [ReplacedByTokenHash] char(64) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[System_Admin_Users] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [Username] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Email] nvarchar(256) COLLATE Turkish_CI_AS NOT NULL,
 [DisplayName] nvarchar(160) COLLATE Turkish_CI_AS NOT NULL,
 [PasswordHash] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [IsActive] bit NOT NULL,
 [IsDeleted] bit NOT NULL,
 [RequirePasswordChange] bit NOT NULL,
 [LastLoginAtUtc] datetime2(3) NULL,
 [LastLoginIp] nvarchar(64) COLLATE Turkish_CI_AS NULL,
 [CreatedAtUtc] datetime2(3) NOT NULL,
 [UpdatedAtUtc] datetime2(3) NULL,
 [MfaEnabled] bit NOT NULL,
 [MfaSecretProtected] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [MfaUpdatedAtUtc] datetime2(0) NULL,
 [MfaRecoveryNote] nvarchar(400) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[User_Profiles] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [User_ID] int NOT NULL,
 [Name] varchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Surname] varchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Mail] varchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Phone] varchar(20) COLLATE Turkish_CI_AS NULL,
 [Location] varchar(100) COLLATE Turkish_CI_AS NULL,
 [Description] varchar(500) COLLATE Turkish_CI_AS NULL,
 [AvatarUrl] nvarchar(1000) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Users] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Username] varchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Password] nvarchar(256) COLLATE Turkish_CI_AS NOT NULL,
 [Mail] varchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Role_ID] int NOT NULL,
 [Is_Active] bit NULL,
 [Is_Delete] bit NULL,
 [Insert_Datetime] datetime NULL,
 [Name] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [Surname] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [IsEmailVerified] bit NOT NULL,
 [EmailVerificationToken] nvarchar(255) COLLATE Turkish_CI_AS NULL,
 [EmailVerificationTokenExpiry] datetime NULL,
 [IsAgent] bit NOT NULL,
 [AgentApiKey] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [AuthSecurityVersion] bigint NOT NULL
);
CREATE TABLE dbo.[UserTermsAcceptances] (
 [UserId] int NOT NULL,
 [TermsVersion] nvarchar(64) COLLATE Turkish_CI_AS NOT NULL,
 [AcceptedAtUtc] datetime2(7) NOT NULL,
 [Source] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[Agents] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Code] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Name] nvarchar(150) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [Is_Active] bit NOT NULL,
 [Is_Delete] bit NOT NULL,
 [Insert_Datetime] datetime NOT NULL,
 [Created_By_User_ID] int NULL,
 [Provider] nvarchar(50) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Principals] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Principal_Type] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL,
 [User_ID] int NULL,
 [Agent_ID] int NULL,
 [Display_Name] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [Is_Active] bit NOT NULL,
 [Insert_Datetime] datetime NOT NULL
);
CREATE TABLE dbo.[ProductColumns] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [ColumnName] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [ColumnLabel] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [ColumnOrder] int NOT NULL,
 [Icon] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [Color] nvarchar(20) COLLATE Turkish_CI_AS NULL,
 [IsDefault] bit NULL,
 [CreatedAt] datetime NULL,
 [UpdatedAt] datetime NULL,
 [IsDeleted] bit NULL,
 [DeletedAt] datetime NULL,
 [DeletedBy] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Status] nvarchar(50) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Task_History] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Task_ID] int NOT NULL,
 [Action_Type] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Field_Changed] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [Old_Value] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [New_Value] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Actor_User_ID] int NULL,
 [Actor_Name] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [Actor_Department] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [Notes] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [Created_At] datetime NOT NULL
);
CREATE TABLE dbo.[TaskAttachments] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [Name] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [Url] nvarchar(2000) COLLATE Turkish_CI_AS NOT NULL,
 [Size] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [UploadedAt] datetime2(7) NOT NULL,
 [UploadedBy] int NOT NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime2(7) NULL,
 [DeletedBy] int NULL
);
CREATE TABLE dbo.[TaskComments] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [Author] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [Principal_ID] int NULL,
 [Text] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime2(7) NOT NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime2(7) NULL,
 [DeletedBy] int NULL
);
CREATE TABLE dbo.[TaskNotes] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [Note] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedBy] int NULL,
 [CreatedAt] datetime NOT NULL,
 [UpdatedAt] datetime NULL,
 [IsDeleted] bit NOT NULL
);
CREATE TABLE dbo.[Tasks] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Title] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Status] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Priority] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL,
 [Assignee] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [DueDate] date NULL,
 [Tags] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(7) NOT NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedAt] datetime2(7) NULL,
 [UpdatedBy] int NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime2(7) NULL,
 [DeletedBy] int NULL,
 [ProductColumnId] int NULL,
 [AssigneeId] int NULL,
 [SprintId] int NULL,
 [StoryPoints] int NULL,
 [BacklogOrder] int NULL,
 [CompletionAt] datetime NULL,
 [BranchName] nvarchar(255) COLLATE Turkish_CI_AS NULL,
 [BranchStartSha] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [GitLabIntegrationId] int NULL,
 [AssigneePrincipalId] int NULL,
 [SprintRevision] bigint NOT NULL
);
CREATE TABLE dbo.[TaskSprintAssignments] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [SprintId] int NOT NULL,
 [AssignmentOrder] int NULL,
 [AddedAt] datetime NOT NULL,
 [AddedBy] int NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime NULL,
 [DeletedBy] int NULL
);
CREATE TABLE dbo.[TaskSprints] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Name] nvarchar(150) COLLATE Turkish_CI_AS NOT NULL,
 [Goal] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [StartDate] date NULL,
 [EndDate] date NULL,
 [Status] nvarchar(30) COLLATE Turkish_CI_AS NOT NULL,
 [CapacityPoints] int NULL,
 [CreatedAt] datetime NOT NULL,
 [CreatedBy] int NULL,
 [UpdatedAt] datetime NULL,
 [UpdatedBy] int NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime NULL,
 [DeletedBy] int NULL,
 [CompletedAt] datetime NULL,
 [CompletionEmailSentAt] datetime NULL
);
CREATE TABLE dbo.[TaskSubTasks] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [Title] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [IsCompleted] bit NOT NULL,
 [AssigneeId] int NULL,
 [Assignee] nvarchar(255) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime NOT NULL,
 [CreatedBy] int NOT NULL,
 [CompletedAt] datetime NULL,
 [CompletedBy] int NULL,
 [UpdatedAt] datetime2(0) NULL,
 [UpdatedBy] nvarchar(240) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[TimeEntries] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Project] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Task] nvarchar(1000) COLLATE Turkish_CI_AS NOT NULL,
 [Category] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Hours] decimal(10,2) NOT NULL,
 [Date] date NOT NULL,
 [Notes] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Developer] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [DeveloperId] int NOT NULL,
 [StartTime] time(7) NOT NULL,
 [EndTime] time(7) NOT NULL,
 [CreatedBy] int NOT NULL,
 [CreatedAt] datetime2(7) NULL,
 [UpdatedAt] datetime2(7) NULL,
 [IsDeleted] bit NULL,
 [TaskId] int NULL
);
CREATE TABLE dbo.[User_Principals] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [User_ID] int NOT NULL,
 [Principal_ID] int NOT NULL,
 [Principal_Type] nvarchar(40) COLLATE Turkish_CI_AS NOT NULL,
 [Is_Active] bit NOT NULL,
 [Created_At] datetime2(0) NOT NULL
);
CREATE TABLE dbo.[BillingPayments] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [AccountId] int NOT NULL,
 [PlanId] int NULL,
 [PaymentDate] datetime2(0) NOT NULL,
 [PlanName] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [BillingPeriod] nvarchar(24) COLLATE Turkish_CI_AS NOT NULL,
 [Amount] decimal(18,2) NOT NULL,
 [Currency] nvarchar(8) COLLATE Turkish_CI_AS NOT NULL,
 [Status] nvarchar(24) COLLATE Turkish_CI_AS NOT NULL,
 [ProviderReference] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [InvoiceId] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [InvoiceAvailable] bit NOT NULL,
 [InvoiceUrl] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(0) NOT NULL
);
CREATE TABLE dbo.[BillingProfiles] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [AccountId] bigint NOT NULL,
 [ProfileName] nvarchar(160) COLLATE Turkish_CI_AS NOT NULL,
 [BillingType] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [BusinessEntityType] nvarchar(32) COLLATE Turkish_CI_AS NULL,
 [FirstName] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [LastName] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [CompanyName] nvarchar(240) COLLATE Turkish_CI_AS NULL,
 [TaxOffice] nvarchar(160) COLLATE Turkish_CI_AS NULL,
 [TaxNumberType] nvarchar(16) COLLATE Turkish_CI_AS NULL,
 [TaxNumberEncrypted] varbinary(max) NULL,
 [TaxNumberNonce] varbinary(12) NULL,
 [TaxNumberAuthTag] varbinary(16) NULL,
 [TaxNumberLookupHash] varbinary(32) NULL,
 [TaxNumberLast4] nvarchar(4) COLLATE Turkish_CI_AS NULL,
 [EncryptionKeyId] nvarchar(80) COLLATE Turkish_CI_AS NULL,
 [Email] nvarchar(254) COLLATE Turkish_CI_AS NOT NULL,
 [Phone] nvarchar(40) COLLATE Turkish_CI_AS NULL,
 [CountryCode] nvarchar(2) COLLATE Turkish_CI_AS NOT NULL,
 [City] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [District] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [AddressLine1] nvarchar(360) COLLATE Turkish_CI_AS NOT NULL,
 [AddressLine2] nvarchar(360) COLLATE Turkish_CI_AS NULL,
 [PostalCode] nvarchar(32) COLLATE Turkish_CI_AS NULL,
 [IsDefault] bit NOT NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [UpdatedAt] datetime2(3) NULL,
 [DeletedAt] datetime2(3) NULL
);
CREATE TABLE dbo.[CartItems] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [CartId] uniqueidentifier NOT NULL,
 [PlanId] bigint NULL,
 [PlanCode] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [BillingInterval] nvarchar(16) COLLATE Turkish_CI_AS NOT NULL,
 [Quantity] int NOT NULL,
 [ApplicableOptions] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [UpdatedAt] datetime2(3) NULL
);
CREATE TABLE dbo.[CheckoutSessions] (
 [Id] uniqueidentifier NOT NULL,
 [AccountId] bigint NOT NULL,
 [Currency] nvarchar(3) COLLATE Turkish_CI_AS NOT NULL,
 [Status] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [ExpiresAt] datetime2(3) NOT NULL,
 [UpdatedAt] datetime2(3) NULL
);
CREATE TABLE dbo.[OrderBillingSnapshots] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [OrderId] uniqueidentifier NOT NULL,
 [BillingType] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [BusinessEntityType] nvarchar(32) COLLATE Turkish_CI_AS NULL,
 [RecipientName] nvarchar(260) COLLATE Turkish_CI_AS NOT NULL,
 [TaxOffice] nvarchar(160) COLLATE Turkish_CI_AS NULL,
 [TaxNumberType] nvarchar(16) COLLATE Turkish_CI_AS NULL,
 [TaxNumberEncrypted] varbinary(max) NULL,
 [TaxNumberNonce] varbinary(12) NULL,
 [TaxNumberAuthTag] varbinary(16) NULL,
 [TaxNumberLookupHash] varbinary(32) NULL,
 [TaxNumberLast4] nvarchar(4) COLLATE Turkish_CI_AS NULL,
 [EncryptionKeyId] nvarchar(80) COLLATE Turkish_CI_AS NULL,
 [Email] nvarchar(254) COLLATE Turkish_CI_AS NOT NULL,
 [Phone] nvarchar(40) COLLATE Turkish_CI_AS NULL,
 [CountryCode] nvarchar(2) COLLATE Turkish_CI_AS NOT NULL,
 [City] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [District] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [AddressLine1] nvarchar(360) COLLATE Turkish_CI_AS NOT NULL,
 [AddressLine2] nvarchar(360) COLLATE Turkish_CI_AS NULL,
 [PostalCode] nvarchar(32) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(3) NOT NULL
);
CREATE TABLE dbo.[OrderItems] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [OrderId] uniqueidentifier NOT NULL,
 [ItemName] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [PlanId] bigint NULL,
 [PlanCode] nvarchar(80) COLLATE Turkish_CI_AS NULL,
 [BillingInterval] nvarchar(16) COLLATE Turkish_CI_AS NULL,
 [Quantity] int NOT NULL,
 [UnitPrice] decimal(18,2) NOT NULL,
 [Subtotal] decimal(18,2) NOT NULL,
 [TaxTotal] decimal(18,2) NOT NULL,
 [Total] decimal(18,2) NOT NULL,
 [SnapshotJson] nvarchar(max) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Orders] (
 [Id] uniqueidentifier NOT NULL,
 [AccountId] bigint NOT NULL,
 [CartId] uniqueidentifier NULL,
 [OrderNumber] nvarchar(40) COLLATE Turkish_CI_AS NOT NULL,
 [Status] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [Currency] nvarchar(3) COLLATE Turkish_CI_AS NOT NULL,
 [Subtotal] decimal(18,2) NOT NULL,
 [DiscountTotal] decimal(18,2) NOT NULL,
 [TaxTotal] decimal(18,2) NOT NULL,
 [GrandTotal] decimal(18,2) NOT NULL,
 [BillingProfileId] bigint NOT NULL,
 [IdempotencyKey] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [UpdatedAt] datetime2(3) NULL,
 [ProviderCode] nvarchar(80) COLLATE Turkish_CI_AS NULL,
 [ProviderReference] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [PaidAtUtc] datetime2(3) NULL
);
CREATE TABLE dbo.[PaymentCallbackEvents] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [Provider] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [ProviderEventId] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [ProviderReference] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [OrderId] uniqueidentifier NULL,
 [EventType] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [Amount] decimal(18,2) NOT NULL,
 [Currency] nvarchar(8) COLLATE Turkish_CI_AS NOT NULL,
 [ReceivedAtUtc] datetime2(3) NOT NULL,
 [ProcessedAtUtc] datetime2(3) NULL,
 [Result] nvarchar(40) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[PaymentProviders] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [Code] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [DisplayName] nvarchar(160) COLLATE Turkish_CI_AS NOT NULL,
 [IsEnabled] bit NOT NULL,
 [IsConfigured] bit NOT NULL,
 [SupportedCurrencies] nvarchar(240) COLLATE Turkish_CI_AS NULL,
 [SupportedPaymentMethods] nvarchar(360) COLLATE Turkish_CI_AS NULL,
 [SortOrder] int NOT NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [UpdatedAt] datetime2(3) NULL,
 [Description] nvarchar(400) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[PlanFeatures] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [PlanId] int NOT NULL,
 [FeatureKey] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [IsEnabled] bit NOT NULL,
 [LimitValue] int NULL
);
CREATE TABLE dbo.[PlanPrices] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [PlanId] int NOT NULL,
 [Currency] nvarchar(8) COLLATE Turkish_CI_AS NOT NULL,
 [Amount] decimal(18,2) NOT NULL,
 [BillingPeriod] nvarchar(24) COLLATE Turkish_CI_AS NOT NULL,
 [IsActive] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NULL
);
CREATE TABLE dbo.[Plans] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [Code] nvarchar(64) COLLATE Turkish_CI_AS NOT NULL,
 [Name] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [IsActive] bit NOT NULL,
 [PriceMonthlyDecimal] decimal(18,2) NOT NULL,
 [Currency] nvarchar(8) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL
);
CREATE TABLE dbo.[SubscriptionEvents] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [SubscriptionId] int NULL,
 [AccountId] int NOT NULL,
 [EventType] nvarchar(120) COLLATE Turkish_CI_AS NOT NULL,
 [PayloadJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(0) NOT NULL
);
CREATE TABLE dbo.[Subscriptions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [AccountId] int NOT NULL,
 [PlanId] int NOT NULL,
 [Status] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [CurrentPeriodStart] datetime2(0) NOT NULL,
 [CurrentPeriodEnd] datetime2(0) NULL,
 [ExternalProvider] nvarchar(64) COLLATE Turkish_CI_AS NULL,
 [ExternalCustomerId] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [ExternalSubscriptionId] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NULL
);
CREATE TABLE dbo.[ChatConversationPins] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [UserId] int NOT NULL,
 [ConversationId] int NOT NULL,
 [SortOrder] int NOT NULL,
 [CreatedAt] datetime NOT NULL,
 [UpdatedAt] datetime NULL,
 [CreatedBy] int NULL,
 [UpdatedBy] int NULL,
 [IsDeleted] bit NOT NULL
);
CREATE TABLE dbo.[ChatGroupMembers] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [GroupId] int NOT NULL,
 [UserId] int NOT NULL,
 [JoinedAt] datetime NOT NULL,
 [IsAdmin] bit NOT NULL
);
CREATE TABLE dbo.[ChatGroups] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Name] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedBy] int NOT NULL,
 [CreatedAt] datetime NOT NULL,
 [IsActive] bit NOT NULL,
 [IsGroup] bit NOT NULL,
 [PhotoUrl] nvarchar(1024) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[ChatMessageMentions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [MessageId] int NOT NULL,
 [UserId] int NOT NULL,
 [CreatedAt] datetime NOT NULL
);
CREATE TABLE dbo.[ChatMessageReactions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [MessageId] int NOT NULL,
 [UserId] int NOT NULL,
 [Emoji] nvarchar(20) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
 [CreatedAt] datetime NOT NULL
);
CREATE TABLE dbo.[ChatMessageReads] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ChatMessageId] int NOT NULL,
 [UserId] int NOT NULL,
 [ReadAt] datetime NOT NULL
);
CREATE TABLE dbo.[ChatMessages] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [GroupId] int NOT NULL,
 [UserId] int NOT NULL,
 [Message] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [SentAt] datetime NOT NULL,
 [ReplyToMessageId] int NULL
);
CREATE TABLE dbo.[ChatPollOptions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [PollId] int NOT NULL,
 [OptionText] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [DisplayOrder] int NULL
);
CREATE TABLE dbo.[ChatPolls] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [GroupId] int NOT NULL,
 [CreatedBy] int NOT NULL,
 [Question] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [CreatedAt] datetime NULL,
 [ExpiresAt] datetime NULL,
 [IsActive] bit NULL
);
CREATE TABLE dbo.[ChatPollVotes] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [PollId] int NOT NULL,
 [OptionId] int NOT NULL,
 [UserId] int NOT NULL,
 [VotedAt] datetime NULL
);
CREATE TABLE dbo.[Messages] (
 [Message_ID] int IDENTITY(1,1) NOT NULL,
 [User_ID] int NOT NULL,
 [Title] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [Content] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [Category] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Is_Read] bit NULL,
 [Created_Date] datetime NULL,
 [Read_Date] datetime NULL,
 [Action_URL] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [Icon] nvarchar(100) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[CalendarEventNotes] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [CalendarEventId] int NOT NULL,
 [AuthorUserId] int NOT NULL,
 [Note] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NOT NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedBy] int NOT NULL
);
CREATE TABLE dbo.[CalendarEventParticipants] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [CalendarEventId] int NOT NULL,
 [UserId] int NOT NULL,
 [InvitationStatus] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL,
 [IsOrganizer] bit NOT NULL,
 [RespondedAt] datetime2(0) NULL,
 [ResponseNote] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NOT NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedBy] int NOT NULL
);
CREATE TABLE dbo.[CalendarEventReminderDeliveries] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [CalendarEventId] int NOT NULL,
 [UserId] int NOT NULL,
 [ReminderMinutes] int NOT NULL,
 [ReminderAtUtc] datetime2(0) NOT NULL,
 [Status] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL,
 [SentAtUtc] datetime2(0) NULL,
 [RetryCount] int NOT NULL,
 [LastError] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [CreatedAtUtc] datetime2(0) NOT NULL,
 [UpdatedAtUtc] datetime2(0) NOT NULL,
 [CreatedBy] int NULL,
 [UpdatedBy] int NULL,
 [IsDeleted] bit NOT NULL,
 [NotificationSentAtUtc] datetime2(0) NULL,
 [EmailSentAtUtc] datetime2(0) NULL,
 [DeliveryType] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[CalendarEventReminders] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [CalendarEventId] int NOT NULL,
 [ReminderMinutes] int NOT NULL,
 [LastTriggeredAt] datetime2(0) NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NOT NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedBy] int NOT NULL
);
CREATE TABLE dbo.[CalendarEvents] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [OwnerUserId] int NOT NULL,
 [DepartmentId] int NULL,
 [RelatedTaskId] int NULL,
 [Title] nvarchar(200) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [StartDateTime] datetime2(0) NOT NULL,
 [EndDateTime] datetime2(0) NOT NULL,
 [AllDay] bit NOT NULL,
 [EventType] nvarchar(40) COLLATE Turkish_CI_AS NOT NULL,
 [Visibility] nvarchar(40) COLLATE Turkish_CI_AS NOT NULL,
 [Location] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [MeetingUrl] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [ReminderMinutes] int NULL,
 [Color] nvarchar(32) COLLATE Turkish_CI_AS NULL,
 [Priority] nvarchar(20) COLLATE Turkish_CI_AS NULL,
 [Status] nvarchar(20) COLLATE Turkish_CI_AS NULL,
 [RecurrenceRule] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [IsDeleted] bit NOT NULL,
 [CreatedAt] datetime2(0) NOT NULL,
 [UpdatedAt] datetime2(0) NOT NULL,
 [CreatedBy] int NOT NULL,
 [UpdatedBy] int NOT NULL
);
CREATE TABLE dbo.[Audit_Logs] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Action] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [EntityType] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [EntityId] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [EntityDisplayName] nvarchar(250) COLLATE Turkish_CI_AS NULL,
 [ActorUserId] int NULL,
 [ActorDisplayNameSnapshot] nvarchar(250) COLLATE Turkish_CI_AS NOT NULL,
 [ActorUsernameSnapshot] nvarchar(250) COLLATE Turkish_CI_AS NULL,
 [ActorEmailSnapshot] nvarchar(320) COLLATE Turkish_CI_AS NULL,
 [TargetUserId] int NULL,
 [TargetDisplayNameSnapshot] nvarchar(250) COLLATE Turkish_CI_AS NULL,
 [Description] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [OldValuesJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [NewValuesJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [ChangedFieldsJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [MetadataJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [IpAddress] nvarchar(64) COLLATE Turkish_CI_AS NULL,
 [UserAgent] nvarchar(512) COLLATE Turkish_CI_AS NULL,
 [CorrelationId] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [RequestId] nvarchar(100) COLLATE Turkish_CI_AS NULL,
 [Source] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Severity] nvarchar(20) COLLATE Turkish_CI_AS NOT NULL,
 [IsSuccess] bit NOT NULL,
 [FailureReason] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [DepartmentId] int NULL
);
CREATE TABLE dbo.[CDN_Files] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [Uploaded_By] int NOT NULL,
 [Module] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Entity_ID] int NULL,
 [Original_Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Stored_Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [File_Path] nvarchar(500) COLLATE Turkish_CI_AS NOT NULL,
 [Mime_Type] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [File_Size] bigint NOT NULL,
 [Upload_Date] datetime NOT NULL,
 [Is_Deleted] bit NOT NULL,
 [Deleted_By] int NULL,
 [Deleted_At] datetime NULL,
 [UploadRequestId] uniqueidentifier NULL
);
CREATE TABLE dbo.[Distributed_Rate_Limit_Counters] (
 [KeyHash] nvarchar(128) COLLATE Turkish_CI_AS NOT NULL,
 [CounterValue] int NOT NULL,
 [WindowStartedAtUtc] datetime2(3) NOT NULL,
 [ExpiresAtUtc] datetime2(3) NOT NULL,
 [UpdatedAtUtc] datetime2(3) NOT NULL
);
CREATE TABLE dbo.[EmailDeliveryAttempts] (
 [Kind] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [EntityId] int NOT NULL,
 [AttemptId] uniqueidentifier NOT NULL,
 [State] nvarchar(16) COLLATE Turkish_CI_AS NOT NULL,
 [WindowStartedAtUtc] datetime2(7) NOT NULL,
 [RequestCount] int NOT NULL,
 [LastRequestedAtUtc] datetime2(7) NOT NULL,
 [LeaseUntilUtc] datetime2(7) NULL,
 [UpdatedAtUtc] datetime2(7) NOT NULL
);
CREATE TABLE dbo.[PluginInstallations] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [PluginKey] nvarchar(150) COLLATE Turkish_CI_AS NOT NULL,
 [IsInstalled] bit NOT NULL,
 [InsertDateTime] datetime NOT NULL,
 [UpdateDateTime] datetime NULL
);
CREATE TABLE dbo.[Product_Git_Integrations] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Provider] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [BaseUrl] nvarchar(300) COLLATE Turkish_CI_AS NOT NULL,
 [ProjectId] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [PersonalAccessToken] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [DefaultBranch] nvarchar(150) COLLATE Turkish_CI_AS NULL,
 [IsActive] bit NOT NULL,
 [CreatedAt] datetime NOT NULL,
 [UpdatedAt] datetime NULL,
 [ProjectName] nvarchar(200) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Product_Invitations] (
 [Invitation_ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [Invited_User_ID] int NULL,
 [Invited_Email] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Invited_User_Name] nvarchar(255) COLLATE Turkish_CI_AS NULL,
 [Invited_By_User_ID] int NOT NULL,
 [Status] tinyint NOT NULL,
 [Role_Name] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [Invited_Date] datetime NOT NULL,
 [Response_Date] datetime NULL,
 [Invitation_Token] nvarchar(255) COLLATE Turkish_CI_AS NULL,
 [Expiry_Date] datetime NULL,
 [RoleId] int NOT NULL,
 [Invite_Token] nvarchar(128) COLLATE Turkish_CI_AS NULL,
 [Token_Expiry] datetime2(7) NULL
);
CREATE TABLE dbo.[System_Admin_ErrorEvents] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [Area] nvarchar(120) COLLATE Turkish_CI_AS NULL,
 [Endpoint] nvarchar(256) COLLATE Turkish_CI_AS NULL,
 [Method] nvarchar(16) COLLATE Turkish_CI_AS NULL,
 [StatusCode] int NULL,
 [Message] nvarchar(1024) COLLATE Turkish_CI_AS NULL,
 [TraceId] nvarchar(128) COLLATE Turkish_CI_AS NULL,
 [CreatedAtUtc] datetime2(3) NOT NULL
);
CREATE TABLE dbo.[TaskDueDateReminderLog] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [TaskId] int NOT NULL,
 [ProductId] int NOT NULL,
 [ReminderType] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL,
 [ReminderDate] date NOT NULL,
 [SentAt] datetime NOT NULL
);
CREATE TABLE dbo.[User_Availability_Preferences] (
 [UserId] int NOT NULL,
 [Preference] nvarchar(16) COLLATE Turkish_CI_AS NOT NULL,
 [Version] bigint NOT NULL,
 [UpdatedAt] datetimeoffset(7) NOT NULL
);
CREATE TABLE dbo.[WebhookDeliveries] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [WebhookId] int NOT NULL,
 [ProductId] int NOT NULL,
 [EventType] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [RequestBody] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [ResponseStatusCode] int NULL,
 [ResponseBody] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [ErrorMessage] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [DurationMs] int NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [AttemptCount] int NOT NULL,
 [Status] nvarchar(32) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[WebhookSubscriptions] (
 [Id] int IDENTITY(1,1) NOT NULL,
 [ProductId] int NOT NULL,
 [Name] nvarchar(160) COLLATE Turkish_CI_AS NOT NULL,
 [EventType] nvarchar(80) COLLATE Turkish_CI_AS NOT NULL,
 [Url] nvarchar(1000) COLLATE Turkish_CI_AS NOT NULL,
 [HttpMethod] nvarchar(12) COLLATE Turkish_CI_AS NOT NULL,
 [HeadersJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [BodyTemplate] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Secret] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [IsActive] bit NOT NULL,
 [CreatedAt] datetime2(3) NOT NULL,
 [CreatedBy] int NULL,
 [UpdatedAt] datetime2(3) NULL,
 [UpdatedBy] int NULL,
 [IsDeleted] bit NOT NULL,
 [DeletedAt] datetime2(3) NULL,
 [DeletedBy] int NULL,
 [DestinationType] nvarchar(30) COLLATE Turkish_CI_AS NOT NULL,
 [MessageMode] nvarchar(30) COLLATE Turkish_CI_AS NOT NULL,
 [MinimumPriority] nvarchar(30) COLLATE Turkish_CI_AS NULL
);
CREATE TABLE dbo.[Support_Ticket_Attachments] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Ticket_ID] int NOT NULL,
 [File_Name] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [File_Size] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [File_Url] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Created_By] int NOT NULL,
 [Created_At] datetime NOT NULL,
 [Is_Deleted] bit NOT NULL
);
CREATE TABLE dbo.[Support_Ticket_History] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Ticket_ID] int NOT NULL,
 [Action_Type] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Field_Changed] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [Old_Value] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [New_Value] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [Actor_User_ID] int NULL,
 [Actor_Name] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [Actor_Department] nvarchar(200) COLLATE Turkish_CI_AS NULL,
 [Notes] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [Created_At] datetime NOT NULL
);
CREATE TABLE dbo.[Support_Ticket_Responses] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Ticket_ID] int NOT NULL,
 [Content] nvarchar(max) COLLATE Turkish_CI_AS NOT NULL,
 [Created_By] int NULL,
 [Created_At] datetime NOT NULL,
 [Is_Deleted] bit NOT NULL
);
CREATE TABLE dbo.[Support_Tickets] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NOT NULL,
 [Title] nvarchar(255) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [Status] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Priority] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Created_By] int NOT NULL,
 [Assigned_To] int NULL,
 [Created_At] datetime NOT NULL,
 [Updated_At] datetime NOT NULL,
 [Completed_At] datetime NULL,
 [Is_Deleted] bit NOT NULL,
 [LastAutomationExecutionId] bigint NULL,
 [AutomationStatus] nvarchar(50) COLLATE Turkish_CI_AS NULL,
 [From_Department] int NULL,
 [To_Department] int NULL
);
CREATE TABLE dbo.[Department_Categories] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Product_ID] int NULL,
 [Code] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Name] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Description] nvarchar(500) COLLATE Turkish_CI_AS NULL,
 [Dashboard_Template_Key] nvarchar(100) COLLATE Turkish_CI_AS NOT NULL,
 [Is_System] bit NOT NULL,
 [Is_Active] bit NOT NULL,
 [Sort_Order] int NOT NULL,
 [Created_By] int NULL,
 [Updated_By] int NULL,
 [Created_At] datetime2(0) NOT NULL,
 [Updated_At] datetime2(0) NOT NULL
);
CREATE TABLE dbo.[UserRoles] (
 [ID] int IDENTITY(1,1) NOT NULL,
 [Name] varchar(50) COLLATE Turkish_CI_AS NOT NULL
);
CREATE TABLE dbo.[AutomationExecutions] (
 [Id] bigint IDENTITY(1,1) NOT NULL,
 [BlueprintId] int NOT NULL,
 [Product_ID] int NOT NULL,
 [TriggerType] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [Status] nvarchar(50) COLLATE Turkish_CI_AS NOT NULL,
 [StartTime] datetime2(7) NULL,
 [EndTime] datetime2(7) NULL,
 [CreatedAt] datetime2(7) NOT NULL,
 [ExecutionDataJson] nvarchar(max) COLLATE Turkish_CI_AS NULL,
 [ErrorMessage] nvarchar(1000) COLLATE Turkish_CI_AS NULL,
 [TriggerId] int NULL,
 [SourceEntityId] bigint NULL,
 [SourceEntityType] nvarchar(50) COLLATE Turkish_CI_AS NULL
);
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [DF_Accounts_DeploymentType] DEFAULT ('SaaS') FOR [DeploymentType];
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [DF_Accounts_Status] DEFAULT ('active') FOR [Status];
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [DF_Accounts_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [DF_Accounts_BillingCurrency] DEFAULT ('TRY') FOR [BillingCurrency];
ALTER TABLE dbo.[AccountUsers] ADD CONSTRAINT [DF_AccountUsers_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[AccountUsers] ADD CONSTRAINT [DF_AccountUsers_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [DF__Department__Role__10216507] DEFAULT ('Member') FOR [Role];
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [DF__Departmen__Joine__11158940] DEFAULT (getutcdate()) FOR [Joined_Date];
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [DF__Departmen__Is_De__1209AD79] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [DF_Department_Users_Is_Primary] DEFAULT ((0)) FOR [Is_Primary];
ALTER TABLE dbo.[Departments] ADD CONSTRAINT [DF__Departmen__Creat__0880433F] DEFAULT (getutcdate()) FOR [Created_Date];
ALTER TABLE dbo.[Departments] ADD CONSTRAINT [DF__Departmen__Updat__09746778] DEFAULT (getutcdate()) FOR [Updated_Date];
ALTER TABLE dbo.[Departments] ADD CONSTRAINT [DF__Departmen__Is_De__0A688BB1] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Departments] ADD CONSTRAINT [DF_Departments_Sort_Order] DEFAULT ((100)) FOR [Sort_Order];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Can_Delete_Tasks] DEFAULT ((0)) FOR [Can_Delete_Tasks];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Created_At] DEFAULT (sysutcdatetime()) FOR [Created_At];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Can_Manage_Sprints] DEFAULT ((0)) FOR [Can_Manage_Sprints];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Can_Edit_Other_Tasks] DEFAULT ((0)) FOR [Can_Edit_Other_Tasks];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Can_Access_Delivery_Control] DEFAULT ((0)) FOR [Can_Access_Delivery_Control];
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [DF_Product_User_Permissions_Can_Assign_Support_Tickets] DEFAULT ((0)) FOR [Can_Assign_Support_Tickets];
ALTER TABLE dbo.[Product_Users] ADD CONSTRAINT [DF_Product_Users_IS_DELETED] DEFAULT ((0)) FOR [IS_DELETED];
ALTER TABLE dbo.[Product_Users] ADD CONSTRAINT [DF_Product_Users_Status] DEFAULT ((1)) FOR [Status];
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [DF_ProductRoles_CanManageMembers] DEFAULT ((0)) FOR [CanManageMembers];
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [DF_ProductRoles_CanAccessDeliveryControl] DEFAULT ((0)) FOR [CanAccessDeliveryControl];
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [DF_ProductRoles_CanAccessBilling] DEFAULT ((0)) FOR [CanAccessBilling];
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [DF_ProductRoles_IsActive] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [DF_ProductRoles_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Login_OTP_Tokens] ADD CONSTRAINT [DF__Login_OTP__Creat__68687968] DEFAULT (getdate()) FOR [Created_At];
ALTER TABLE dbo.[Login_OTP_Tokens] ADD CONSTRAINT [DF__Login_OTP__Is_Us__695C9DA1] DEFAULT ((0)) FOR [Is_Used];
ALTER TABLE dbo.[Password_Reset_Tokens] ADD CONSTRAINT [DF__Password___Creat__62AFA012] DEFAULT (getdate()) FOR [Created_At];
ALTER TABLE dbo.[Password_Reset_Tokens] ADD CONSTRAINT [DF__Password___Is_Co__63A3C44B] DEFAULT ((0)) FOR [Is_Code_Used];
ALTER TABLE dbo.[Password_Reset_Tokens] ADD CONSTRAINT [DF__Password___Is_Re__6497E884] DEFAULT ((0)) FOR [Is_Reset_Used];
ALTER TABLE dbo.[RefreshTokens] ADD CONSTRAINT [DF__RefreshTo__Creat__3E1D39E1] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[RefreshTokens] ADD CONSTRAINT [DF__RefreshTo__IsRev__3F115E1A] DEFAULT ((0)) FOR [IsRevoked];
ALTER TABLE dbo.[RefreshTokens] ADD CONSTRAINT [DF_RefreshTokens_AuthSecurityVersion] DEFAULT ((0)) FOR [AuthSecurityVersion];
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [DF_SmtpSettings_Port] DEFAULT ((587)) FOR [Port];
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [DF_SmtpSettings_Ssl] DEFAULT ((1)) FOR [Enable_Ssl];
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [DF_SmtpSettings_IsActive] DEFAULT ((1)) FOR [Is_Active];
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [DF_SmtpSettings_IsDeleted] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [DF_SmtpSettings_CreatedAt] DEFAULT (getdate()) FOR [Created_At];
ALTER TABLE dbo.[System_Admin_RefreshTokens] ADD CONSTRAINT [DF_System_Admin_RefreshTokens_CreatedAtUtc] DEFAULT (sysutcdatetime()) FOR [CreatedAtUtc];
ALTER TABLE dbo.[System_Admin_RefreshTokens] ADD CONSTRAINT [DF_System_Admin_RefreshTokens_IsRevoked] DEFAULT ((0)) FOR [IsRevoked];
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [DF_System_Admin_Users_IsActive] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [DF_System_Admin_Users_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [DF_System_Admin_Users_RequirePasswordChange] DEFAULT ((0)) FOR [RequirePasswordChange];
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [DF_System_Admin_Users_CreatedAtUtc] DEFAULT (sysutcdatetime()) FOR [CreatedAtUtc];
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [DF_System_Admin_Users_MfaEnabled] DEFAULT ((0)) FOR [MfaEnabled];
ALTER TABLE dbo.[User_Profiles] ADD CONSTRAINT [DF_User_Profiles_Description] DEFAULT (' ') FOR [Description];
ALTER TABLE dbo.[Users] ADD CONSTRAINT [DF__Users__IsEmailVe__0C85DE4D] DEFAULT ((0)) FOR [IsEmailVerified];
ALTER TABLE dbo.[Users] ADD CONSTRAINT [DF_Users_IsAgent] DEFAULT ((0)) FOR [IsAgent];
ALTER TABLE dbo.[Users] ADD CONSTRAINT [DF_Users_AuthSecurityVersion] DEFAULT ((0)) FOR [AuthSecurityVersion];
ALTER TABLE dbo.[UserTermsAcceptances] ADD CONSTRAINT [DF__UserTerms__Accep__75AD65ED] DEFAULT (sysutcdatetime()) FOR [AcceptedAtUtc];
ALTER TABLE dbo.[Agents] ADD CONSTRAINT [DF_Agents_Is_Active] DEFAULT ((1)) FOR [Is_Active];
ALTER TABLE dbo.[Agents] ADD CONSTRAINT [DF_Agents_Is_Delete] DEFAULT ((0)) FOR [Is_Delete];
ALTER TABLE dbo.[Agents] ADD CONSTRAINT [DF_Agents_Insert_Datetime] DEFAULT (getdate()) FOR [Insert_Datetime];
ALTER TABLE dbo.[Principals] ADD CONSTRAINT [DF_Principals_Is_Active] DEFAULT ((1)) FOR [Is_Active];
ALTER TABLE dbo.[Principals] ADD CONSTRAINT [DF_Principals_Insert_Datetime] DEFAULT (getdate()) FOR [Insert_Datetime];
ALTER TABLE dbo.[ProductColumns] ADD CONSTRAINT [DF__ProductCo__IsDef__7D0E9093] DEFAULT ((0)) FOR [IsDefault];
ALTER TABLE dbo.[ProductColumns] ADD CONSTRAINT [DF__ProductCo__Creat__7E02B4CC] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ProductColumns] ADD CONSTRAINT [DF__ProductCo__IsDel__7EF6D905] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[ProductColumns] ADD CONSTRAINT [DF__ProductCo__Statu__29E1370A] DEFAULT ('todo') FOR [Status];
ALTER TABLE dbo.[Task_History] ADD CONSTRAINT [DF_Task_History_Created_At] DEFAULT (getdate()) FOR [Created_At];
ALTER TABLE dbo.[TaskAttachments] ADD CONSTRAINT [DF__TaskAttac__Uploa__37703C52] DEFAULT (getdate()) FOR [UploadedAt];
ALTER TABLE dbo.[TaskAttachments] ADD CONSTRAINT [DF__TaskAttac__IsDel__3864608B] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[TaskComments] ADD CONSTRAINT [DF__TaskComme__Creat__30C33EC3] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[TaskComments] ADD CONSTRAINT [DF__TaskComme__IsDel__31B762FC] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[TaskNotes] ADD CONSTRAINT [DF_TaskNotes_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[TaskNotes] ADD CONSTRAINT [DF_TaskNotes_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [DF__Tasks__Status__2739D489] DEFAULT ('todo') FOR [Status];
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [DF__Tasks__Priority__282DF8C2] DEFAULT ('medium') FOR [Priority];
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [DF__Tasks__CreatedAt__29221CFB] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [DF__Tasks__IsDeleted__2A164134] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [DF_Tasks_SprintRevision] DEFAULT ((0)) FOR [SprintRevision];
ALTER TABLE dbo.[TaskSprintAssignments] ADD CONSTRAINT [DF_TaskSprintAssignments_AddedAt] DEFAULT (getdate()) FOR [AddedAt];
ALTER TABLE dbo.[TaskSprintAssignments] ADD CONSTRAINT [DF_TaskSprintAssignments_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[TaskSprints] ADD CONSTRAINT [DF_TaskSprints_Status] DEFAULT ('planned') FOR [Status];
ALTER TABLE dbo.[TaskSprints] ADD CONSTRAINT [DF_TaskSprints_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[TaskSprints] ADD CONSTRAINT [DF_TaskSprints_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[TaskSubTasks] ADD CONSTRAINT [DF__TaskSubTa__IsCom__0EC32C7A] DEFAULT ((0)) FOR [IsCompleted];
ALTER TABLE dbo.[TaskSubTasks] ADD CONSTRAINT [DF__TaskSubTa__Creat__0FB750B3] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[TimeEntries] ADD CONSTRAINT [DF__TimeEntri__Creat__1EA48E88] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[TimeEntries] ADD CONSTRAINT [DF__TimeEntri__Updat__1F98B2C1] DEFAULT (getdate()) FOR [UpdatedAt];
ALTER TABLE dbo.[TimeEntries] ADD CONSTRAINT [DF__TimeEntri__IsDel__208CD6FA] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[User_Principals] ADD CONSTRAINT [DF_User_Principals_Is_Active] DEFAULT ((1)) FOR [Is_Active];
ALTER TABLE dbo.[User_Principals] ADD CONSTRAINT [DF_User_Principals_Created_At] DEFAULT (sysutcdatetime()) FOR [Created_At];
ALTER TABLE dbo.[BillingPayments] ADD CONSTRAINT [DF_BillingPayments_PaymentDate] DEFAULT (sysutcdatetime()) FOR [PaymentDate];
ALTER TABLE dbo.[BillingPayments] ADD CONSTRAINT [DF_BillingPayments_BillingPeriod] DEFAULT ('Monthly') FOR [BillingPeriod];
ALTER TABLE dbo.[BillingPayments] ADD CONSTRAINT [DF_BillingPayments_InvoiceAvailable] DEFAULT ((0)) FOR [InvoiceAvailable];
ALTER TABLE dbo.[BillingPayments] ADD CONSTRAINT [DF_BillingPayments_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[BillingProfiles] ADD CONSTRAINT [DF_BillingProfiles_IsDefault] DEFAULT ((0)) FOR [IsDefault];
ALTER TABLE dbo.[BillingProfiles] ADD CONSTRAINT [DF_BillingProfiles_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[BillingProfiles] ADD CONSTRAINT [DF_BillingProfiles_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[CartItems] ADD CONSTRAINT [DF_CartItems_Quantity] DEFAULT ((1)) FOR [Quantity];
ALTER TABLE dbo.[CartItems] ADD CONSTRAINT [DF_CartItems_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[CheckoutSessions] ADD CONSTRAINT [DF_CheckoutSessions_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[OrderBillingSnapshots] ADD CONSTRAINT [DF_OrderBillingSnapshots_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Orders] ADD CONSTRAINT [DF_Orders_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[PaymentCallbackEvents] ADD CONSTRAINT [DF_PaymentCallbackEvents_ReceivedAtUtc] DEFAULT (sysutcdatetime()) FOR [ReceivedAtUtc];
ALTER TABLE dbo.[PaymentProviders] ADD CONSTRAINT [DF_PaymentProviders_IsEnabled] DEFAULT ((0)) FOR [IsEnabled];
ALTER TABLE dbo.[PaymentProviders] ADD CONSTRAINT [DF_PaymentProviders_IsConfigured] DEFAULT ((0)) FOR [IsConfigured];
ALTER TABLE dbo.[PaymentProviders] ADD CONSTRAINT [DF_PaymentProviders_SortOrder] DEFAULT ((100)) FOR [SortOrder];
ALTER TABLE dbo.[PaymentProviders] ADD CONSTRAINT [DF_PaymentProviders_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[PlanFeatures] ADD CONSTRAINT [DF_PlanFeatures_IsEnabled] DEFAULT ((1)) FOR [IsEnabled];
ALTER TABLE dbo.[PlanPrices] ADD CONSTRAINT [DF_PlanPrices_BillingPeriod] DEFAULT ('Monthly') FOR [BillingPeriod];
ALTER TABLE dbo.[PlanPrices] ADD CONSTRAINT [DF_PlanPrices_IsActive] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[PlanPrices] ADD CONSTRAINT [DF_PlanPrices_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [DF_Plans_IsActive] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [DF_Plans_PriceMonthly] DEFAULT ((0)) FOR [PriceMonthlyDecimal];
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [DF_Plans_Currency] DEFAULT ('TRY') FOR [Currency];
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [DF_Plans_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[SubscriptionEvents] ADD CONSTRAINT [DF_SubscriptionEvents_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[Subscriptions] ADD CONSTRAINT [DF_Subscriptions_Status] DEFAULT ('active') FOR [Status];
ALTER TABLE dbo.[Subscriptions] ADD CONSTRAINT [DF_Subscriptions_CurrentPeriodStart] DEFAULT (sysutcdatetime()) FOR [CurrentPeriodStart];
ALTER TABLE dbo.[Subscriptions] ADD CONSTRAINT [DF_Subscriptions_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatConversationPins] ADD CONSTRAINT [DF_ChatConversationPins_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatConversationPins] ADD CONSTRAINT [DF_ChatConversationPins_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[ChatGroupMembers] ADD CONSTRAINT [DF__ChatGroup__Joine__690797E6] DEFAULT (getdate()) FOR [JoinedAt];
ALTER TABLE dbo.[ChatGroupMembers] ADD CONSTRAINT [DF__ChatGroup__IsAdm__69FBBC1F] DEFAULT ((0)) FOR [IsAdmin];
ALTER TABLE dbo.[ChatGroups] ADD CONSTRAINT [DF__ChatGroup__Creat__65370702] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatGroups] ADD CONSTRAINT [DF__ChatGroup__IsAct__662B2B3B] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[ChatGroups] ADD CONSTRAINT [DF__ChatGroup__IsGro__58671BC9] DEFAULT ((0)) FOR [IsGroup];
ALTER TABLE dbo.[ChatMessageMentions] ADD CONSTRAINT [DF__ChatMessa__Creat__6F4A8121] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatMessageReactions] ADD CONSTRAINT [DF__ChatMessa__Creat__090A5324] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatMessageReads] ADD CONSTRAINT [DF__ChatMessa__ReadA__72910220] DEFAULT (getdate()) FOR [ReadAt];
ALTER TABLE dbo.[ChatMessages] ADD CONSTRAINT [DF__ChatMessa__SentA__6DCC4D03] DEFAULT (getdate()) FOR [SentAt];
ALTER TABLE dbo.[ChatPolls] ADD CONSTRAINT [DF__ChatPolls__Creat__72E607DB] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[ChatPolls] ADD CONSTRAINT [DF__ChatPolls__IsAct__73DA2C14] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[ChatPollVotes] ADD CONSTRAINT [DF__ChatPollV__Voted__02284B6B] DEFAULT (getdate()) FOR [VotedAt];
ALTER TABLE dbo.[Messages] ADD CONSTRAINT [DF__Messages__Is_Rea__6FE99F9F] DEFAULT ((0)) FOR [Is_Read];
ALTER TABLE dbo.[Messages] ADD CONSTRAINT [DF__Messages__Create__70DDC3D8] DEFAULT (getdate()) FOR [Created_Date];
ALTER TABLE dbo.[CalendarEventNotes] ADD CONSTRAINT [DF_CalendarEventNotes_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[CalendarEventNotes] ADD CONSTRAINT [DF_CalendarEventNotes_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[CalendarEventNotes] ADD CONSTRAINT [DF_CalendarEventNotes_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [DF_CalendarEventParticipants_InvitationStatus] DEFAULT (N'Pending') FOR [InvitationStatus];
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [DF_CalendarEventParticipants_IsOrganizer] DEFAULT ((0)) FOR [IsOrganizer];
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [DF_CalendarEventParticipants_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [DF_CalendarEventParticipants_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [DF_CalendarEventParticipants_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [DF_CalendarEventReminderDeliveries_Status] DEFAULT ('Pending') FOR [Status];
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [DF_CalendarEventReminderDeliveries_RetryCount] DEFAULT ((0)) FOR [RetryCount];
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [DF_CalendarEventReminderDeliveries_CreatedAtUtc] DEFAULT (sysutcdatetime()) FOR [CreatedAtUtc];
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [DF_CalendarEventReminderDeliveries_UpdatedAtUtc] DEFAULT (sysutcdatetime()) FOR [UpdatedAtUtc];
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [DF_CalendarEventReminderDeliveries_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[CalendarEventReminders] ADD CONSTRAINT [DF_CalendarEventReminders_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[CalendarEventReminders] ADD CONSTRAINT [DF_CalendarEventReminders_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[CalendarEventReminders] ADD CONSTRAINT [DF_CalendarEventReminders_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_AllDay] DEFAULT ((0)) FOR [AllDay];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_EventType] DEFAULT (N'Meeting') FOR [EventType];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_Visibility] DEFAULT (N'Private') FOR [Visibility];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_CreatedAt] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [DF_CalendarEvents_UpdatedAt] DEFAULT (getdate()) FOR [UpdatedAt];
ALTER TABLE dbo.[Audit_Logs] ADD CONSTRAINT [DF_Audit_Logs_Source] DEFAULT ('Backend') FOR [Source];
ALTER TABLE dbo.[Audit_Logs] ADD CONSTRAINT [DF_Audit_Logs_Severity] DEFAULT ('Info') FOR [Severity];
ALTER TABLE dbo.[Audit_Logs] ADD CONSTRAINT [DF_Audit_Logs_IsSuccess] DEFAULT ((1)) FOR [IsSuccess];
ALTER TABLE dbo.[Audit_Logs] ADD CONSTRAINT [DF_Audit_Logs_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[CDN_Files] ADD CONSTRAINT [DF__CDN_Files__Modul__51851410] DEFAULT ('general') FOR [Module];
ALTER TABLE dbo.[CDN_Files] ADD CONSTRAINT [DF__CDN_Files__Uploa__52793849] DEFAULT (getdate()) FOR [Upload_Date];
ALTER TABLE dbo.[CDN_Files] ADD CONSTRAINT [DF__CDN_Files__Is_De__536D5C82] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[PluginInstallations] ADD CONSTRAINT [DF__PluginIns__IsIns__284DF453] DEFAULT ((0)) FOR [IsInstalled];
ALTER TABLE dbo.[PluginInstallations] ADD CONSTRAINT [DF__PluginIns__Inser__2942188C] DEFAULT (getdate()) FOR [InsertDateTime];
ALTER TABLE dbo.[Product_Git_Integrations] ADD CONSTRAINT [DF__Product_G__Provi__58F12BAE] DEFAULT ('gitlab') FOR [Provider];
ALTER TABLE dbo.[Product_Git_Integrations] ADD CONSTRAINT [DF__Product_G__IsAct__59E54FE7] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[Product_Git_Integrations] ADD CONSTRAINT [DF__Product_G__Creat__5AD97420] DEFAULT (getdate()) FOR [CreatedAt];
ALTER TABLE dbo.[Product_Invitations] ADD CONSTRAINT [DF__Product_I__Statu__6477ECF3] DEFAULT ((0)) FOR [Status];
ALTER TABLE dbo.[Product_Invitations] ADD CONSTRAINT [DF__Product_I__Invit__656C112C] DEFAULT (getdate()) FOR [Invited_Date];
ALTER TABLE dbo.[System_Admin_ErrorEvents] ADD CONSTRAINT [DF_System_Admin_ErrorEvents_CreatedAtUtc] DEFAULT (sysutcdatetime()) FOR [CreatedAtUtc];
ALTER TABLE dbo.[TaskDueDateReminderLog] ADD CONSTRAINT [DF__TaskDueDa__SentA__407A839F] DEFAULT (getdate()) FOR [SentAt];
ALTER TABLE dbo.[User_Availability_Preferences] ADD CONSTRAINT [DF_User_Availability_Preferences_Preference] DEFAULT (N'Online') FOR [Preference];
ALTER TABLE dbo.[User_Availability_Preferences] ADD CONSTRAINT [DF_User_Availability_Preferences_Version] DEFAULT ((1)) FOR [Version];
ALTER TABLE dbo.[User_Availability_Preferences] ADD CONSTRAINT [DF_User_Availability_Preferences_UpdatedAt] DEFAULT (sysdatetimeoffset()) FOR [UpdatedAt];
ALTER TABLE dbo.[WebhookDeliveries] ADD CONSTRAINT [DF_WebhookDeliveries_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[WebhookDeliveries] ADD CONSTRAINT [DF_WebhookDeliveries_AttemptCount] DEFAULT ((1)) FOR [AttemptCount];
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [DF_WebhookSubscriptions_HttpMethod] DEFAULT ('POST') FOR [HttpMethod];
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [DF_WebhookSubscriptions_IsActive] DEFAULT ((1)) FOR [IsActive];
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [DF_WebhookSubscriptions_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [DF_WebhookSubscriptions_IsDeleted] DEFAULT ((0)) FOR [IsDeleted];
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [DF_WebhookSubscriptions_DestinationType] DEFAULT ('manual') FOR [DestinationType];
ALTER TABLE dbo.[Support_Ticket_Attachments] ADD CONSTRAINT [DF__Support_T__Creat__2610A626] DEFAULT (getutcdate()) FOR [Created_At];
ALTER TABLE dbo.[Support_Ticket_Attachments] ADD CONSTRAINT [DF__Support_T__Is_De__2704CA5F] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Support_Ticket_History] ADD CONSTRAINT [DF_Support_Ticket_History_Created_At] DEFAULT (getutcdate()) FOR [Created_At];
ALTER TABLE dbo.[Support_Ticket_Responses] ADD CONSTRAINT [DF__Support_T__Creat__2057CCD0] DEFAULT (getutcdate()) FOR [Created_At];
ALTER TABLE dbo.[Support_Ticket_Responses] ADD CONSTRAINT [DF__Support_T__Is_De__214BF109] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Statu__16CE6296] DEFAULT ('open') FOR [Status];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Prior__17C286CF] DEFAULT ('medium') FOR [Priority];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Creat__18B6AB08] DEFAULT (getutcdate()) FOR [Created_At];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Updat__19AACF41] DEFAULT (getutcdate()) FOR [Updated_At];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Is_De__1A9EF37A] DEFAULT ((0)) FOR [Is_Deleted];
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [DF__Support_T__Autom__4FD1D5C8] DEFAULT ('idle') FOR [AutomationStatus];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Template] DEFAULT ('general') FOR [Dashboard_Template_Key];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Is_System] DEFAULT ((0)) FOR [Is_System];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Is_Active] DEFAULT ((1)) FOR [Is_Active];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Sort_Order] DEFAULT ((100)) FOR [Sort_Order];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Created_At] DEFAULT (sysutcdatetime()) FOR [Created_At];
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [DF_Department_Categories_Updated_At] DEFAULT (sysutcdatetime()) FOR [Updated_At];
ALTER TABLE dbo.[AutomationExecutions] ADD CONSTRAINT [DF__Automatio__Trigg__1D4655FB] DEFAULT ('manual') FOR [TriggerType];
ALTER TABLE dbo.[AutomationExecutions] ADD CONSTRAINT [DF__Automatio__Statu__1E3A7A34] DEFAULT ('pending') FOR [Status];
ALTER TABLE dbo.[AutomationExecutions] ADD CONSTRAINT [DF__Automatio__Creat__1F2E9E6D] DEFAULT (getutcdate()) FOR [CreatedAt];
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [PK_Accounts] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[Accounts] ADD CONSTRAINT [UX_Accounts_Slug] UNIQUE NONCLUSTERED ([Slug] ASC);
ALTER TABLE dbo.[AccountUsers] ADD CONSTRAINT [PK_AccountUsers] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[AccountUsers] ADD CONSTRAINT [UX_AccountUsers_Account_User] UNIQUE NONCLUSTERED ([AccountId] ASC,[UserId] ASC);
CREATE NONCLUSTERED INDEX [IDX_DepartmentUsers_DepartmentID] ON dbo.[Department_Users] ([Department_ID] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IDX_DepartmentUsers_IsDeleted] ON dbo.[Department_Users] ([Is_Deleted] ASC);
CREATE NONCLUSTERED INDEX [IDX_DepartmentUsers_UserID] ON dbo.[Department_Users] ([User_ID] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_Department_Users_Department_User] ON dbo.[Department_Users] ([Department_ID] ASC,[User_ID] ASC,[Is_Deleted] ASC) INCLUDE ([Role],[Joined_Date],[Is_Primary]);
CREATE NONCLUSTERED INDEX [IX_Department_Users_User_Primary] ON dbo.[Department_Users] ([User_ID] ASC,[Is_Primary] ASC,[Is_Deleted] ASC) INCLUDE ([Department_ID]);
CREATE NONCLUSTERED INDEX [IX_DepartmentUsers_DeliveryControl_User] ON dbo.[Department_Users] ([User_ID] ASC,[Department_ID] ASC,[Is_Deleted] ASC);
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [PK__Departme__3214EC27A33A048C] PRIMARY KEY CLUSTERED ([ID] ASC);
ALTER TABLE dbo.[Department_Users] ADD CONSTRAINT [UQ_DepartmentUsers_Unique] UNIQUE NONCLUSTERED ([Department_ID] ASC,[User_ID] ASC);
CREATE NONCLUSTERED INDEX [IDX_Departments_CreatedBy] ON dbo.[Departments] ([Created_By] ASC);
CREATE NONCLUSTERED INDEX [IDX_Departments_IsDeleted] ON dbo.[Departments] ([Is_Deleted] ASC);
CREATE NONCLUSTERED INDEX [IDX_Departments_ProductID] ON dbo.[Departments] ([Product_ID] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_Departments_Product_Category] ON dbo.[Departments] ([Product_ID] ASC,[Category_ID] ASC,[Is_Deleted] ASC,[Sort_Order] ASC) INCLUDE ([Name],[Description]);
CREATE NONCLUSTERED INDEX [IX_Departments_Product_Code] ON dbo.[Departments] ([Product_ID] ASC,[Code] ASC) INCLUDE ([Name],[Sort_Order],[Is_Deleted]);
CREATE NONCLUSTERED INDEX [IX_Departments_Product_Email] ON dbo.[Departments] ([Product_ID] ASC,[Email] ASC) WHERE ([Email] IS NOT NULL);
ALTER TABLE dbo.[Departments] ADD CONSTRAINT [PK__Departme__3214EC27891C8EDE] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Departments_Product_Code_Active] ON dbo.[Departments] ([Product_ID] ASC,[Code] ASC) WHERE ([Is_Deleted]=(0) AND [Code] IS NOT NULL);
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [PK_Product_User_Permissions] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[Product_User_Permissions] ADD CONSTRAINT [UX_Product_User_Permissions_Product_User] UNIQUE NONCLUSTERED ([Product_ID] ASC,[User_ID] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductUsers_DeliveryControl_ProductUserRole] ON dbo.[Product_Users] ([Product_ID] ASC,[User_ID] ASC,[IS_DELETED] ASC,[RoleId] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductUsers_ProductId_IsDeleted] ON dbo.[Product_Users] ([Product_ID] ASC,[IS_DELETED] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductUsers_ProductRole_ProductUser] ON dbo.[Product_Users] ([Product_ID] ASC,[User_ID] ASC,[IS_DELETED] ASC,[RoleId] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductUsers_UserId_ProductId_IsDeleted] ON dbo.[Product_Users] ([User_ID] ASC,[Product_ID] ASC,[IS_DELETED] ASC);
ALTER TABLE dbo.[Product_Users] ADD CONSTRAINT [PK_Product_Users] PRIMARY KEY CLUSTERED ([ID] ASC);
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [PK_ProductRoles] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [UQ_ProductRoles_Key] UNIQUE NONCLUSTERED ([Key] ASC);
ALTER TABLE dbo.[ProductRoles] ADD CONSTRAINT [UQ_ProductRoles_Name] UNIQUE NONCLUSTERED ([Name] ASC);
CREATE NONCLUSTERED INDEX [IX_Products_AccountId] ON dbo.[Products] ([AccountId] ASC) INCLUDE ([ID]);
CREATE NONCLUSTERED INDEX [IX_Products_Manager_Status_Name] ON dbo.[Products] ([Manager_User_ID] ASC,[Status] ASC,[Name] ASC);
ALTER TABLE dbo.[Products] ADD CONSTRAINT [PK_Products] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_LOT_TempToken] ON dbo.[Login_OTP_Tokens] ([Temp_Token] ASC);
ALTER TABLE dbo.[Login_OTP_Tokens] ADD CONSTRAINT [PK_Login_OTP_Tokens] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Password_Reset_Tokens_Email_Code_Active] ON dbo.[Password_Reset_Tokens] ([Email] ASC,[Code] ASC,[Is_Code_Used] ASC,[Expires_At] ASC) INCLUDE ([User_ID]);
CREATE NONCLUSTERED INDEX [IX_Password_Reset_Tokens_Email_Reset_Active] ON dbo.[Password_Reset_Tokens] ([Email] ASC,[Reset_Token] ASC,[Is_Reset_Used] ASC,[Expires_At] ASC) INCLUDE ([User_ID]) WHERE ([Reset_Token] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Password_Reset_Tokens_User_Active] ON dbo.[Password_Reset_Tokens] ([User_ID] ASC,[Is_Code_Used] ASC,[Is_Reset_Used] ASC,[Expires_At] ASC);
CREATE NONCLUSTERED INDEX [IX_PRT_Email] ON dbo.[Password_Reset_Tokens] ([Email] ASC);
ALTER TABLE dbo.[Password_Reset_Tokens] ADD CONSTRAINT [PK_Password_Reset_Tokens] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_RefreshTokens_AuthSession] ON dbo.[RefreshTokens] ([UserId] ASC,[AuthSessionId] ASC) INCLUDE ([IsRevoked],[ExpiresAt],[AuthSecurityVersion]);
CREATE NONCLUSTERED INDEX [IX_RefreshTokens_Token] ON dbo.[RefreshTokens] ([Token] ASC);
CREATE NONCLUSTERED INDEX [IX_RefreshTokens_UserId] ON dbo.[RefreshTokens] ([UserId] ASC);
ALTER TABLE dbo.[RefreshTokens] ADD CONSTRAINT [PK__RefreshT__3214EC07146338DE] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[Smtp_Settings] ADD CONSTRAINT [PK_SmtpSettings] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_System_Admin_RefreshTokens_AdminUser_Active] ON dbo.[System_Admin_RefreshTokens] ([AdminUserId] ASC,[IsRevoked] ASC,[ExpiresAtUtc] ASC);
CREATE NONCLUSTERED INDEX [IX_System_Admin_RefreshTokens_AdminUserId_IsRevoked] ON dbo.[System_Admin_RefreshTokens] ([AdminUserId] ASC,[IsRevoked] ASC) INCLUDE ([ExpiresAtUtc]);
ALTER TABLE dbo.[System_Admin_RefreshTokens] ADD CONSTRAINT [PK_System_Admin_RefreshTokens] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_System_Admin_RefreshTokens_TokenHash] ON dbo.[System_Admin_RefreshTokens] ([TokenHash] ASC);
ALTER TABLE dbo.[System_Admin_Users] ADD CONSTRAINT [PK_System_Admin_Users] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_System_Admin_Users_Email] ON dbo.[System_Admin_Users] ([Email] ASC) WHERE ([IsDeleted]=(0));
CREATE UNIQUE NONCLUSTERED INDEX [UX_System_Admin_Users_Username] ON dbo.[System_Admin_Users] ([Username] ASC) WHERE ([IsDeleted]=(0));
ALTER TABLE dbo.[User_Profiles] ADD CONSTRAINT [PK_User_Profiles] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Users_EmailVerificationToken] ON dbo.[Users] ([EmailVerificationToken] ASC) WHERE ([EmailVerificationToken] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Users_License_Active] ON dbo.[Users] ([Is_Delete] ASC,[Is_Active] ASC) INCLUDE ([ID]);
ALTER TABLE dbo.[Users] ADD CONSTRAINT [PK_Users] PRIMARY KEY CLUSTERED ([ID] ASC);
ALTER TABLE dbo.[Users] ADD CONSTRAINT [UQ_Users_Mail] UNIQUE NONCLUSTERED ([Mail] ASC);
ALTER TABLE dbo.[Users] ADD CONSTRAINT [UQ_Users_Username] UNIQUE NONCLUSTERED ([Username] ASC);
ALTER TABLE dbo.[UserTermsAcceptances] ADD CONSTRAINT [PK_UserTermsAcceptances] PRIMARY KEY CLUSTERED ([UserId] ASC,[TermsVersion] ASC);
CREATE NONCLUSTERED INDEX [IX_Agents_Assignable] ON dbo.[Agents] ([Is_Delete] ASC,[Is_Active] ASC,[Name] ASC,[ID] ASC);
ALTER TABLE dbo.[Agents] ADD CONSTRAINT [PK__Agents__3214EC27C79498E4] PRIMARY KEY CLUSTERED ([ID] ASC);
ALTER TABLE dbo.[Agents] ADD CONSTRAINT [UQ_Agents_Code] UNIQUE NONCLUSTERED ([Code] ASC);
ALTER TABLE dbo.[Principals] ADD CONSTRAINT [PK__Principa__3214EC27FF1A97F7] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Principals_Agent_ID] ON dbo.[Principals] ([Agent_ID] ASC) WHERE ([Agent_ID] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Principals_User_ID] ON dbo.[Principals] ([User_ID] ASC) WHERE ([User_ID] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_ProductColumns_DeliveryControl_Status] ON dbo.[ProductColumns] ([Id] ASC,[Status] ASC,[IsDeleted] ASC) INCLUDE ([ColumnLabel],[ColumnName]);
CREATE NONCLUSTERED INDEX [IX_ProductColumns_IsDeleted] ON dbo.[ProductColumns] ([IsDeleted] ASC,[ProductId] ASC,[ColumnOrder] ASC) INCLUDE ([ColumnLabel],[Icon],[Color]);
CREATE NONCLUSTERED INDEX [IX_ProductColumns_Product_Order] ON dbo.[ProductColumns] ([ProductId] ASC,[IsDeleted] ASC,[ColumnOrder] ASC,[Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductColumns_ProductId_IsDeleted_ColumnOrder] ON dbo.[ProductColumns] ([ProductId] ASC,[IsDeleted] ASC,[ColumnOrder] ASC);
ALTER TABLE dbo.[ProductColumns] ADD CONSTRAINT [PK__ProductC__3214EC078CAC27B4] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_Task_History_Task_Created] ON dbo.[Task_History] ([Task_ID] ASC,[Created_At] DESC);
CREATE NONCLUSTERED INDEX [IX_Task_History_TaskId_CreatedAt] ON dbo.[Task_History] ([Task_ID] ASC,[Created_At] DESC);
ALTER TABLE dbo.[Task_History] ADD CONSTRAINT [PK__Task_His__3214EC274B9353D4] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskAttachments_IsDeleted] ON dbo.[TaskAttachments] ([IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskAttachments_TaskId] ON dbo.[TaskAttachments] ([TaskId] ASC);
ALTER TABLE dbo.[TaskAttachments] ADD CONSTRAINT [PK__TaskAtta__3214EC0769015340] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskComments_IsDeleted] ON dbo.[TaskComments] ([IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskComments_Task] ON dbo.[TaskComments] ([TaskId] ASC,[IsDeleted] ASC,[CreatedAt] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskComments_TaskId] ON dbo.[TaskComments] ([TaskId] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskComments_TaskId_IsDeleted] ON dbo.[TaskComments] ([TaskId] ASC,[IsDeleted] ASC);
ALTER TABLE dbo.[TaskComments] ADD CONSTRAINT [PK__TaskComm__3214EC07BE7C5BF0] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskNotes_Task] ON dbo.[TaskNotes] ([TaskId] ASC,[IsDeleted] ASC,[Id] DESC);
ALTER TABLE dbo.[TaskNotes] ADD CONSTRAINT [PK__TaskNote__3214EC0709906ABC] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_TaskNotes_TaskId_Active] ON dbo.[TaskNotes] ([TaskId] ASC) WHERE ([IsDeleted]=(0));
CREATE NONCLUSTERED INDEX [IX_Tasks_Assignee] ON dbo.[Tasks] ([Assignee] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_DeliveryControl_Product_DueDate] ON dbo.[Tasks] ([ProductId] ASC,[DueDate] ASC,[ProductColumnId] ASC) INCLUDE ([Title],[Priority],[AssigneeId],[AssigneePrincipalId],[Assignee],[IsDeleted]);
CREATE NONCLUSTERED INDEX [IX_Tasks_DueDate] ON dbo.[Tasks] ([DueDate] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_GitLabIntegrationId] ON dbo.[Tasks] ([GitLabIntegrationId] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_IsDeleted] ON dbo.[Tasks] ([IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_Priority] ON dbo.[Tasks] ([Priority] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_Product_NotDeleted] ON dbo.[Tasks] ([ProductId] ASC,[IsDeleted] ASC,[Id] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_ProductId] ON dbo.[Tasks] ([ProductId] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_ProductId_BacklogOrder] ON dbo.[Tasks] ([ProductId] ASC,[BacklogOrder] ASC,[IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_ProductId_IsDeleted_BacklogOrder_UpdatedAt] ON dbo.[Tasks] ([ProductId] ASC,[IsDeleted] ASC,[BacklogOrder] ASC,[UpdatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Tasks_ProductId_SprintId] ON dbo.[Tasks] ([ProductId] ASC,[SprintId] ASC,[IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_Tasks_Status] ON dbo.[Tasks] ([Status] ASC);
ALTER TABLE dbo.[Tasks] ADD CONSTRAINT [PK__Tasks__3214EC0761F53029] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskSprintAssignments_SprintId_IsDeleted_TaskId] ON dbo.[TaskSprintAssignments] ([SprintId] ASC,[IsDeleted] ASC,[TaskId] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskSprintAssignments_SprintId_TaskId] ON dbo.[TaskSprintAssignments] ([SprintId] ASC,[TaskId] ASC,[IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskSprintAssignments_Task] ON dbo.[TaskSprintAssignments] ([TaskId] ASC,[IsDeleted] ASC) INCLUDE ([SprintId]);
CREATE NONCLUSTERED INDEX [IX_TaskSprintAssignments_TaskId_SprintId] ON dbo.[TaskSprintAssignments] ([TaskId] ASC,[SprintId] ASC,[IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskSprintAssignments_TaskId_SprintId_IsDeleted] ON dbo.[TaskSprintAssignments] ([TaskId] ASC,[SprintId] ASC,[IsDeleted] ASC);
ALTER TABLE dbo.[TaskSprintAssignments] ADD CONSTRAINT [PK__TaskSpri__3214EC07975129A1] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_TaskSprintAssignments_TaskId_SprintId_Active] ON dbo.[TaskSprintAssignments] ([TaskId] ASC,[SprintId] ASC) WHERE ([IsDeleted]=(0));
CREATE NONCLUSTERED INDEX [IX_TaskSprints_ProductId_Status] ON dbo.[TaskSprints] ([ProductId] ASC,[Status] ASC,[IsDeleted] ASC);
ALTER TABLE dbo.[TaskSprints] ADD CONSTRAINT [PK__TaskSpri__3214EC070170AB02] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_TaskSprints_OneActivePerProduct] ON dbo.[TaskSprints] ([ProductId] ASC) WHERE ([IsDeleted]=(0) AND [Status]=N'active');
CREATE NONCLUSTERED INDEX [IX_TaskSubTasks_Task] ON dbo.[TaskSubTasks] ([TaskId] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskSubTasks_TaskId] ON dbo.[TaskSubTasks] ([TaskId] ASC);
ALTER TABLE dbo.[TaskSubTasks] ADD CONSTRAINT [PK_TaskSubTasks] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_Date] ON dbo.[TimeEntries] ([Date] ASC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_DeveloperId] ON dbo.[TimeEntries] ([DeveloperId] ASC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_IsDeleted] ON dbo.[TimeEntries] ([IsDeleted] ASC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_Product_Date] ON dbo.[TimeEntries] ([ProductId] ASC,[IsDeleted] ASC,[Date] DESC,[StartTime] DESC) INCLUDE ([TaskId],[DeveloperId]);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_ProductId] ON dbo.[TimeEntries] ([ProductId] ASC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_Task] ON dbo.[TimeEntries] ([TaskId] ASC,[IsDeleted] ASC,[Date] DESC);
CREATE NONCLUSTERED INDEX [IX_TimeEntries_TaskId] ON dbo.[TimeEntries] ([TaskId] ASC) WHERE ([TaskId] IS NOT NULL);
ALTER TABLE dbo.[TimeEntries] ADD CONSTRAINT [PK__TimeEntr__3214EC07A6549927] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[User_Principals] ADD CONSTRAINT [PK_User_Principals] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_User_Principals_User_Principal] ON dbo.[User_Principals] ([User_ID] ASC,[Principal_ID] ASC,[Principal_Type] ASC);
CREATE NONCLUSTERED INDEX [IX_BillingPayments_Account_Date] ON dbo.[BillingPayments] ([AccountId] ASC,[PaymentDate] DESC,[Id] DESC);
ALTER TABLE dbo.[BillingPayments] ADD CONSTRAINT [PK_BillingPayments] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_BillingProfiles_Account_Active] ON dbo.[BillingProfiles] ([AccountId] ASC,[IsDeleted] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_BillingProfiles_TaxLookup] ON dbo.[BillingProfiles] ([AccountId] ASC,[TaxNumberType] ASC,[TaxNumberLookupHash] ASC) WHERE ([IsDeleted]=(0) AND [TaxNumberLookupHash] IS NOT NULL);
ALTER TABLE dbo.[BillingProfiles] ADD CONSTRAINT [PK_BillingProfiles] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_BillingProfiles_Default] ON dbo.[BillingProfiles] ([AccountId] ASC) WHERE ([IsDefault]=(1) AND [IsDeleted]=(0));
CREATE NONCLUSTERED INDEX [IX_CartItems_CartId] ON dbo.[CartItems] ([CartId] ASC);
ALTER TABLE dbo.[CartItems] ADD CONSTRAINT [PK_CartItems] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_CheckoutSessions_Account_Status] ON dbo.[CheckoutSessions] ([AccountId] ASC,[Status] ASC,[ExpiresAt] ASC);
ALTER TABLE dbo.[CheckoutSessions] ADD CONSTRAINT [PK_CheckoutSessions] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[OrderBillingSnapshots] ADD CONSTRAINT [PK_OrderBillingSnapshots] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_OrderBillingSnapshots_OrderId] ON dbo.[OrderBillingSnapshots] ([OrderId] ASC);
CREATE NONCLUSTERED INDEX [IX_OrderItems_OrderId] ON dbo.[OrderItems] ([OrderId] ASC);
ALTER TABLE dbo.[OrderItems] ADD CONSTRAINT [PK_OrderItems] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_Orders_Account_Status] ON dbo.[Orders] ([AccountId] ASC,[Status] ASC,[CreatedAt] DESC);
ALTER TABLE dbo.[Orders] ADD CONSTRAINT [PK_Orders] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Orders_Idempotency] ON dbo.[Orders] ([AccountId] ASC,[IdempotencyKey] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Orders_OrderNumber] ON dbo.[Orders] ([OrderNumber] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Orders_Provider_Reference] ON dbo.[Orders] ([ProviderCode] ASC,[ProviderReference] ASC) WHERE ([ProviderReference] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_PaymentCallbackEvents_Order] ON dbo.[PaymentCallbackEvents] ([OrderId] ASC,[ReceivedAtUtc] DESC);
CREATE NONCLUSTERED INDEX [IX_PaymentCallbackEvents_OrderId] ON dbo.[PaymentCallbackEvents] ([OrderId] ASC);
ALTER TABLE dbo.[PaymentCallbackEvents] ADD CONSTRAINT [PK_PaymentCallbackEvents] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_PaymentCallbackEvents_Provider_Event] ON dbo.[PaymentCallbackEvents] ([Provider] ASC,[ProviderEventId] ASC);
ALTER TABLE dbo.[PaymentProviders] ADD CONSTRAINT [PK_PaymentProviders] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_PaymentProviders_Code] ON dbo.[PaymentProviders] ([Code] ASC);
ALTER TABLE dbo.[PlanFeatures] ADD CONSTRAINT [PK_PlanFeatures] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[PlanFeatures] ADD CONSTRAINT [UX_PlanFeatures_Plan_Feature] UNIQUE NONCLUSTERED ([PlanId] ASC,[FeatureKey] ASC);
ALTER TABLE dbo.[PlanPrices] ADD CONSTRAINT [PK_PlanPrices] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[PlanPrices] ADD CONSTRAINT [UX_PlanPrices_Plan_Currency_Period] UNIQUE NONCLUSTERED ([PlanId] ASC,[Currency] ASC,[BillingPeriod] ASC);
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [PK_Plans] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[Plans] ADD CONSTRAINT [UX_Plans_Code] UNIQUE NONCLUSTERED ([Code] ASC);
ALTER TABLE dbo.[SubscriptionEvents] ADD CONSTRAINT [PK_SubscriptionEvents] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[Subscriptions] ADD CONSTRAINT [PK_Subscriptions] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatConversationPins_Conversation] ON dbo.[ChatConversationPins] ([ConversationId] ASC,[UserId] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatConversationPins_UserSort_Active] ON dbo.[ChatConversationPins] ([ProductId] ASC,[UserId] ASC,[SortOrder] ASC) WHERE ([IsDeleted]=(0));
ALTER TABLE dbo.[ChatConversationPins] ADD CONSTRAINT [PK__ChatConv__3214EC077716F30C] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_ChatConversationPins_UserConversation_Active] ON dbo.[ChatConversationPins] ([ProductId] ASC,[UserId] ASC,[ConversationId] ASC) WHERE ([IsDeleted]=(0));
ALTER TABLE dbo.[ChatGroupMembers] ADD CONSTRAINT [PK__ChatGrou__3214EC074B760D72] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[ChatGroups] ADD CONSTRAINT [PK__ChatGrou__3214EC07E1E56C91] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatMessageMentions_MessageId] ON dbo.[ChatMessageMentions] ([MessageId] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatMessageMentions_UserId] ON dbo.[ChatMessageMentions] ([UserId] ASC);
ALTER TABLE dbo.[ChatMessageMentions] ADD CONSTRAINT [PK__ChatMess__3214EC07D8BC4A44] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatMessageReactions_MessageId] ON dbo.[ChatMessageReactions] ([MessageId] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatMessageReactions_UserId] ON dbo.[ChatMessageReactions] ([UserId] ASC);
ALTER TABLE dbo.[ChatMessageReactions] ADD CONSTRAINT [PK__ChatMess__3214EC07ABD541BB] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[ChatMessageReactions] ADD CONSTRAINT [UQ_MessageReaction] UNIQUE NONCLUSTERED ([MessageId] ASC,[UserId] ASC,[Emoji] ASC);
ALTER TABLE dbo.[ChatMessageReads] ADD CONSTRAINT [PK__ChatMess__3214EC07BD8FC4CA] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[ChatMessageReads] ADD CONSTRAINT [UQ_ChatMessageReads] UNIQUE NONCLUSTERED ([ChatMessageId] ASC,[UserId] ASC);
ALTER TABLE dbo.[ChatMessages] ADD CONSTRAINT [PK__ChatMess__3214EC07DFA168E7] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPollOptions_PollId] ON dbo.[ChatPollOptions] ([PollId] ASC);
ALTER TABLE dbo.[ChatPollOptions] ADD CONSTRAINT [PK__ChatPoll__3214EC07C2EF6978] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPolls_CreatedBy] ON dbo.[ChatPolls] ([CreatedBy] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPolls_GroupId] ON dbo.[ChatPolls] ([GroupId] ASC);
ALTER TABLE dbo.[ChatPolls] ADD CONSTRAINT [PK__ChatPoll__3214EC07F16F2FFF] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPollVotes_OptionId] ON dbo.[ChatPollVotes] ([OptionId] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPollVotes_PollId] ON dbo.[ChatPollVotes] ([PollId] ASC);
CREATE NONCLUSTERED INDEX [IX_ChatPollVotes_UserId] ON dbo.[ChatPollVotes] ([UserId] ASC);
ALTER TABLE dbo.[ChatPollVotes] ADD CONSTRAINT [PK__ChatPoll__3214EC07617E05DC] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[ChatPollVotes] ADD CONSTRAINT [UQ__ChatPoll__30EC12AF9725CE58] UNIQUE NONCLUSTERED ([PollId] ASC,[UserId] ASC);
CREATE NONCLUSTERED INDEX [IDX_Messages_User] ON dbo.[Messages] ([User_ID] ASC,[Is_Read] ASC,[Created_Date] DESC);
CREATE NONCLUSTERED INDEX [IX_Messages_UserId_IsRead] ON dbo.[Messages] ([User_ID] ASC,[Is_Read] ASC);
ALTER TABLE dbo.[Messages] ADD CONSTRAINT [PK__Messages__F5A446E2FEB51774] PRIMARY KEY CLUSTERED ([Message_ID] ASC);
CREATE NONCLUSTERED INDEX [IX_CalendarEventNotes_EventId] ON dbo.[CalendarEventNotes] ([CalendarEventId] ASC,[IsDeleted] ASC,[UpdatedAt] DESC) INCLUDE ([AuthorUserId]);
ALTER TABLE dbo.[CalendarEventNotes] ADD CONSTRAINT [PK_CalendarEventNotes] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_CalendarEventParticipants_EventId] ON dbo.[CalendarEventParticipants] ([CalendarEventId] ASC,[IsDeleted] ASC) INCLUDE ([UserId],[InvitationStatus],[IsOrganizer]);
CREATE NONCLUSTERED INDEX [IX_CalendarEventParticipants_UserId_Status] ON dbo.[CalendarEventParticipants] ([UserId] ASC,[InvitationStatus] ASC,[IsDeleted] ASC) INCLUDE ([CalendarEventId],[RespondedAt]);
ALTER TABLE dbo.[CalendarEventParticipants] ADD CONSTRAINT [PK_CalendarEventParticipants] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_CalendarEventParticipants_Event_User] ON dbo.[CalendarEventParticipants] ([CalendarEventId] ASC,[UserId] ASC);
CREATE NONCLUSTERED INDEX [IX_CalendarEventReminderDeliveries_Due] ON dbo.[CalendarEventReminderDeliveries] ([Status] ASC,[ReminderAtUtc] ASC,[Id] ASC) INCLUDE ([CalendarEventId],[UserId],[ReminderMinutes],[RetryCount]) WHERE ([IsDeleted]=(0));
ALTER TABLE dbo.[CalendarEventReminderDeliveries] ADD CONSTRAINT [PK_CalendarEventReminderDeliveries] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_CalendarEventReminderDeliveries_Event_User_Type] ON dbo.[CalendarEventReminderDeliveries] ([CalendarEventId] ASC,[UserId] ASC,[DeliveryType] ASC) WHERE ([IsDeleted]=(0));
CREATE UNIQUE NONCLUSTERED INDEX [UX_CalendarEventReminderDeliveries_Event_User_Type_Active] ON dbo.[CalendarEventReminderDeliveries] ([CalendarEventId] ASC,[UserId] ASC,[DeliveryType] ASC) WHERE ([IsDeleted]=(0));
CREATE NONCLUSTERED INDEX [IX_CalendarEventReminders_EventId] ON dbo.[CalendarEventReminders] ([CalendarEventId] ASC,[IsDeleted] ASC,[ReminderMinutes] ASC);
ALTER TABLE dbo.[CalendarEventReminders] ADD CONSTRAINT [PK_CalendarEventReminders] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_CalendarEvents_OwnerUserId] ON dbo.[CalendarEvents] ([OwnerUserId] ASC,[StartDateTime] ASC) INCLUDE ([ProductId],[Visibility],[IsDeleted]);
CREATE NONCLUSTERED INDEX [IX_CalendarEvents_Product_Date] ON dbo.[CalendarEvents] ([ProductId] ASC,[StartDateTime] ASC,[EndDateTime] ASC) INCLUDE ([OwnerUserId],[Visibility],[IsDeleted]);
CREATE NONCLUSTERED INDEX [IX_CalendarEvents_ProductId_DateRange] ON dbo.[CalendarEvents] ([ProductId] ASC,[StartDateTime] ASC,[EndDateTime] ASC) INCLUDE ([OwnerUserId],[Visibility],[DepartmentId],[RelatedTaskId],[EventType],[Priority],[Status],[IsDeleted]);
ALTER TABLE dbo.[CalendarEvents] ADD CONSTRAINT [PK_CalendarEvents] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Action_Severity] ON dbo.[Audit_Logs] ([ProductId] ASC,[Action] ASC,[Severity] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_CorrelationId] ON dbo.[Audit_Logs] ([CorrelationId] ASC) WHERE ([CorrelationId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Department_Action_CreatedAt] ON dbo.[Audit_Logs] ([DepartmentId] ASC,[Action] ASC,[CreatedAt] DESC) WHERE ([DepartmentId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Department_Actor_CreatedAt] ON dbo.[Audit_Logs] ([DepartmentId] ASC,[ActorUserId] ASC,[CreatedAt] DESC) WHERE ([DepartmentId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Department_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[DepartmentId] ASC,[CreatedAt] DESC,[Id] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Department_Entity] ON dbo.[Audit_Logs] ([DepartmentId] ASC,[EntityType] ASC,[EntityId] ASC) WHERE ([DepartmentId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Action_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[Action] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Actor_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[ActorUserId] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[CreatedAt] DESC) INCLUDE ([Action],[EntityType],[ActorUserId],[Severity],[IsSuccess]);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Department_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[DepartmentId] ASC,[CreatedAt] DESC) INCLUDE ([Action],[EntityType],[ActorUserId],[TargetUserId],[Severity],[IsSuccess]);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Entity] ON dbo.[Audit_Logs] ([ProductId] ASC,[EntityType] ASC,[EntityId] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Severity_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[Severity] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_Audit_Logs_Product_Target_CreatedAt] ON dbo.[Audit_Logs] ([ProductId] ASC,[TargetUserId] ASC,[CreatedAt] DESC);
ALTER TABLE dbo.[Audit_Logs] ADD CONSTRAINT [PK_Audit_Logs] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_CDN_Files_Product_Active_Storage] ON dbo.[CDN_Files] ([Product_ID] ASC,[Is_Deleted] ASC) INCLUDE ([File_Size]);
CREATE NONCLUSTERED INDEX [IX_CDN_Files_Product_Module] ON dbo.[CDN_Files] ([Product_ID] ASC,[Module] ASC,[Upload_Date] DESC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_CDN_Files_StorageRetention] ON dbo.[CDN_Files] ([Product_ID] ASC,[Is_Deleted] ASC,[Deleted_At] ASC) INCLUDE ([File_Size]);
CREATE NONCLUSTERED INDEX [IX_CDN_Files_Uploader] ON dbo.[CDN_Files] ([Uploaded_By] ASC) WHERE ([Is_Deleted]=(0));
ALTER TABLE dbo.[CDN_Files] ADD CONSTRAINT [PK_CDN_Files] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_CDN_Files_UploadRequest] ON dbo.[CDN_Files] ([Product_ID] ASC,[Uploaded_By] ASC,[UploadRequestId] ASC) WHERE ([UploadRequestId] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Distributed_Rate_Limit_Counters_ExpiresAtUtc] ON dbo.[Distributed_Rate_Limit_Counters] ([ExpiresAtUtc] ASC);
ALTER TABLE dbo.[Distributed_Rate_Limit_Counters] ADD CONSTRAINT [PK_Distributed_Rate_Limit_Counters] PRIMARY KEY CLUSTERED ([KeyHash] ASC);
ALTER TABLE dbo.[EmailDeliveryAttempts] ADD CONSTRAINT [PK_EmailDeliveryAttempts] PRIMARY KEY CLUSTERED ([Kind] ASC,[EntityId] ASC);
CREATE NONCLUSTERED INDEX [IX_PluginInstallations_PluginKey] ON dbo.[PluginInstallations] ([PluginKey] ASC);
ALTER TABLE dbo.[PluginInstallations] ADD CONSTRAINT [PK__PluginIn__3214EC076AAA28CC] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_PluginInstallations_PluginKey] ON dbo.[PluginInstallations] ([PluginKey] ASC);
ALTER TABLE dbo.[Product_Git_Integrations] ADD CONSTRAINT [PK__Product___3214EC07759BCBD8] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductInvitations_Email] ON dbo.[Product_Invitations] ([Invited_Email] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductInvitations_ProductID] ON dbo.[Product_Invitations] ([Product_ID] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductInvitations_RoleId] ON dbo.[Product_Invitations] ([RoleId] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductInvitations_Status] ON dbo.[Product_Invitations] ([Status] ASC);
CREATE NONCLUSTERED INDEX [IX_ProductInvitations_Token] ON dbo.[Product_Invitations] ([Invitation_Token] ASC);
ALTER TABLE dbo.[Product_Invitations] ADD CONSTRAINT [PK__Product___41C0DCC5FEE64411] PRIMARY KEY CLUSTERED ([Invitation_ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_ProductInvitations_InviteToken] ON dbo.[Product_Invitations] ([Invite_Token] ASC) WHERE ([Invite_Token] IS NOT NULL);
ALTER TABLE dbo.[System_Admin_ErrorEvents] ADD CONSTRAINT [PK_System_Admin_ErrorEvents] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_TaskDueDateReminderLog_Product_SentAt] ON dbo.[TaskDueDateReminderLog] ([ProductId] ASC,[SentAt] ASC);
ALTER TABLE dbo.[TaskDueDateReminderLog] ADD CONSTRAINT [PK__TaskDueD__3214EC07619219F4] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_TaskDueDateReminderLog_Task_Type_Date] ON dbo.[TaskDueDateReminderLog] ([TaskId] ASC,[ReminderType] ASC,[ReminderDate] ASC);
ALTER TABLE dbo.[User_Availability_Preferences] ADD CONSTRAINT [PK_User_Availability_Preferences] PRIMARY KEY CLUSTERED ([UserId] ASC);
CREATE NONCLUSTERED INDEX [IX_WebhookDeliveries_Webhook_Created] ON dbo.[WebhookDeliveries] ([WebhookId] ASC,[CreatedAt] DESC);
CREATE NONCLUSTERED INDEX [IX_WebhookDeliveries_Webhook_CreatedAt] ON dbo.[WebhookDeliveries] ([WebhookId] ASC,[CreatedAt] DESC);
ALTER TABLE dbo.[WebhookDeliveries] ADD CONSTRAINT [PK_WebhookDeliveries] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_WebhookSubscriptions_Product_Active] ON dbo.[WebhookSubscriptions] ([ProductId] ASC,[IsDeleted] ASC,[IsActive] ASC,[EventType] ASC);
CREATE NONCLUSTERED INDEX [IX_WebhookSubscriptions_Product_Event] ON dbo.[WebhookSubscriptions] ([ProductId] ASC,[EventType] ASC,[IsActive] ASC,[IsDeleted] ASC);
ALTER TABLE dbo.[WebhookSubscriptions] ADD CONSTRAINT [PK_WebhookSubscriptions] PRIMARY KEY CLUSTERED ([Id] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Attachments_CreatedBy] ON dbo.[Support_Ticket_Attachments] ([Created_By] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Attachments_Ticket_Active_Created] ON dbo.[Support_Ticket_Attachments] ([Ticket_ID] ASC,[Is_Deleted] ASC,[Created_At] DESC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Attachments_TicketId] ON dbo.[Support_Ticket_Attachments] ([Ticket_ID] ASC) WHERE ([Is_Deleted]=(0));
ALTER TABLE dbo.[Support_Ticket_Attachments] ADD CONSTRAINT [PK__Support___3214EC27ED2D335F] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_History_Ticket_Created] ON dbo.[Support_Ticket_History] ([Ticket_ID] ASC,[Created_At] DESC);
ALTER TABLE dbo.[Support_Ticket_History] ADD CONSTRAINT [PK_Support_Ticket_History] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Responses_CreatedBy] ON dbo.[Support_Ticket_Responses] ([Created_By] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Responses_Ticket_Active_Created] ON dbo.[Support_Ticket_Responses] ([Ticket_ID] ASC,[Is_Deleted] ASC,[Created_At] ASC,[ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Ticket_Responses_TicketId] ON dbo.[Support_Ticket_Responses] ([Ticket_ID] ASC) WHERE ([Is_Deleted]=(0));
ALTER TABLE dbo.[Support_Ticket_Responses] ADD CONSTRAINT [PK__Support___3214EC27068EBA1B] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Tickets_AssignedTo] ON dbo.[Support_Tickets] ([Assigned_To] ASC) WHERE ([Assigned_To] IS NOT NULL);
CREATE NONCLUSTERED INDEX [IX_Support_Tickets_CreatedBy] ON dbo.[Support_Tickets] ([Created_By] ASC);
CREATE NONCLUSTERED INDEX [IX_Support_Tickets_Priority] ON dbo.[Support_Tickets] ([Priority] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_Support_Tickets_ProductId] ON dbo.[Support_Tickets] ([Product_ID] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_Support_Tickets_Status] ON dbo.[Support_Tickets] ([Status] ASC) WHERE ([Is_Deleted]=(0));
CREATE NONCLUSTERED INDEX [IX_SupportTickets_DeliveryControl_Product_Status] ON dbo.[Support_Tickets] ([Product_ID] ASC,[Status] ASC,[Priority] ASC,[To_Department] ASC,[Assigned_To] ASC) INCLUDE ([Title],[Created_At],[Completed_At],[Is_Deleted]);
ALTER TABLE dbo.[Support_Tickets] ADD CONSTRAINT [PK__Support___3214EC272A7DFA1E] PRIMARY KEY CLUSTERED ([ID] ASC);
ALTER TABLE dbo.[Department_Categories] ADD CONSTRAINT [PK_Department_Categories] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Department_Categories_Global_Code_Active] ON dbo.[Department_Categories] ([Code] ASC) WHERE ([Is_Active]=(1));
CREATE UNIQUE NONCLUSTERED INDEX [UX_Department_Categories_Product_Code] ON dbo.[Department_Categories] ([Product_ID] ASC,[Code] ASC) WHERE ([Product_ID] IS NOT NULL);
CREATE UNIQUE NONCLUSTERED INDEX [UX_Department_Categories_System_Code] ON dbo.[Department_Categories] ([Code] ASC) WHERE ([Product_ID] IS NULL);
ALTER TABLE dbo.[UserRoles] ADD CONSTRAINT [PK_UserRoles] PRIMARY KEY CLUSTERED ([ID] ASC);
CREATE NONCLUSTERED INDEX [IX_BlueprintId] ON dbo.[AutomationExecutions] ([BlueprintId] ASC);
CREATE NONCLUSTERED INDEX [IX_CreatedAt] ON dbo.[AutomationExecutions] ([CreatedAt] ASC);
CREATE NONCLUSTERED INDEX [IX_Product_ID] ON dbo.[AutomationExecutions] ([Product_ID] ASC);
CREATE NONCLUSTERED INDEX [IX_Status] ON dbo.[AutomationExecutions] ([Status] ASC);
CREATE NONCLUSTERED INDEX [IX_TriggerType] ON dbo.[AutomationExecutions] ([TriggerType] ASC);
ALTER TABLE dbo.[AutomationExecutions] ADD CONSTRAINT [PK__Automati__3214EC07CBED1197] PRIMARY KEY CLUSTERED ([Id] ASC);
ALTER TABLE dbo.[UserTermsAcceptances] WITH CHECK ADD CONSTRAINT [CK_UserTermsAcceptances_Source] CHECK ([Source]='invitation' OR [Source]='registration');
ALTER TABLE dbo.[Principals] WITH CHECK ADD CONSTRAINT [CK_Principals_OnlyOneRef] CHECK ([Principal_Type]='USER' AND [User_ID] IS NOT NULL AND [Agent_ID] IS NULL OR [Principal_Type]='AGENT' AND [Agent_ID] IS NOT NULL AND [User_ID] IS NULL);
ALTER TABLE dbo.[Principals] WITH CHECK ADD CONSTRAINT [CK_Principals_Type] CHECK ([Principal_Type]='AGENT' OR [Principal_Type]='USER');
ALTER TABLE dbo.[AccountUsers] WITH CHECK ADD CONSTRAINT [FK_AccountUsers_Accounts] FOREIGN KEY ([AccountId]) REFERENCES dbo.[Accounts] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[AccountUsers] WITH CHECK ADD CONSTRAINT [FK_AccountUsers_Users] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Department_Users] WITH CHECK ADD CONSTRAINT [FK_DepartmentUsers_Department] FOREIGN KEY ([Department_ID]) REFERENCES dbo.[Departments] ([ID]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[Department_Users] WITH CHECK ADD CONSTRAINT [FK_DepartmentUsers_User] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Departments] WITH CHECK ADD CONSTRAINT [FK_Departments_CreatedBy] FOREIGN KEY ([Created_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Departments] WITH CHECK ADD CONSTRAINT [FK_Departments_Department_Categories] FOREIGN KEY ([Category_ID]) REFERENCES dbo.[Department_Categories] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Departments] WITH CHECK ADD CONSTRAINT [FK_Departments_Product] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_User_Permissions] WITH CHECK ADD CONSTRAINT [FK_Product_User_Permissions_Products] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_User_Permissions] WITH CHECK ADD CONSTRAINT [FK_Product_User_Permissions_Users] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Users] WITH CHECK ADD CONSTRAINT [FK_Product_Users_Products] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Users] WITH CHECK ADD CONSTRAINT [FK_Product_Users_Users] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Users] WITH CHECK ADD CONSTRAINT [FK_ProductUsers_ProductRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES dbo.[ProductRoles] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Products] WITH CHECK ADD CONSTRAINT [FK_Products_Accounts] FOREIGN KEY ([AccountId]) REFERENCES dbo.[Accounts] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Products] WITH CHECK ADD CONSTRAINT [FK_Products_Users] FOREIGN KEY ([Owner_User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Products] WITH CHECK ADD CONSTRAINT [FK_Products_Users1] FOREIGN KEY ([Manager_User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Login_OTP_Tokens] WITH CHECK ADD CONSTRAINT [FK_LOT_User] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Password_Reset_Tokens] WITH CHECK ADD CONSTRAINT [FK_PRT_User] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[RefreshTokens] WITH CHECK ADD CONSTRAINT [FK_RefreshTokens_Users] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Smtp_Settings] WITH CHECK ADD CONSTRAINT [FK_SmtpSettings_CreatedBy] FOREIGN KEY ([Created_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Smtp_Settings] WITH CHECK ADD CONSTRAINT [FK_SmtpSettings_UpdatedBy] FOREIGN KEY ([Updated_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[System_Admin_RefreshTokens] WITH CHECK ADD CONSTRAINT [FK_System_Admin_RefreshTokens_AdminUser] FOREIGN KEY ([AdminUserId]) REFERENCES dbo.[System_Admin_Users] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[User_Profiles] WITH CHECK ADD CONSTRAINT [FK_User_Profiles_Users] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Users] WITH CHECK ADD CONSTRAINT [FK_Users_UserRoles] FOREIGN KEY ([Role_ID]) REFERENCES dbo.[UserRoles] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[UserTermsAcceptances] WITH CHECK ADD CONSTRAINT [FK_UserTermsAcceptances_User] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[Agents] WITH CHECK ADD CONSTRAINT [FK_Agents_CreatedByUser] FOREIGN KEY ([Created_By_User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Principals] WITH CHECK ADD CONSTRAINT [FK_Principals_Agent] FOREIGN KEY ([Agent_ID]) REFERENCES dbo.[Agents] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Principals] WITH CHECK ADD CONSTRAINT [FK_Principals_User] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ProductColumns] WITH CHECK ADD CONSTRAINT [FK_ProductColumns_Product] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Task_History] WITH CHECK ADD CONSTRAINT [FK_Task_History_Task] FOREIGN KEY ([Task_ID]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskAttachments] WITH CHECK ADD CONSTRAINT [FK_TaskAttachments_DeletedBy] FOREIGN KEY ([DeletedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskAttachments] WITH CHECK ADD CONSTRAINT [FK_TaskAttachments_Tasks] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskAttachments] WITH CHECK ADD CONSTRAINT [FK_TaskAttachments_UploadedBy] FOREIGN KEY ([UploadedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskComments] WITH CHECK ADD CONSTRAINT [FK_TaskComments_DeletedBy] FOREIGN KEY ([DeletedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskComments] WITH CHECK ADD CONSTRAINT [FK_TaskComments_Principal_ID] FOREIGN KEY ([Principal_ID]) REFERENCES dbo.[Principals] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskComments] WITH CHECK ADD CONSTRAINT [FK_TaskComments_Tasks] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskNotes] WITH CHECK ADD CONSTRAINT [FK_TaskNotes_Tasks] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_AssigneePrincipal] FOREIGN KEY ([AssigneePrincipalId]) REFERENCES dbo.[Principals] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_DeletedBy] FOREIGN KEY ([DeletedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_ProductColumn] FOREIGN KEY ([ProductColumnId]) REFERENCES dbo.[ProductColumns] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_ProductGitIntegrations] FOREIGN KEY ([GitLabIntegrationId]) REFERENCES dbo.[Product_Git_Integrations] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_Products] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_TaskSprints] FOREIGN KEY ([SprintId]) REFERENCES dbo.[TaskSprints] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Tasks] WITH CHECK ADD CONSTRAINT [FK_Tasks_UpdatedBy] FOREIGN KEY ([UpdatedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskSprintAssignments] WITH CHECK ADD CONSTRAINT [FK_TaskSprintAssignments_Sprint] FOREIGN KEY ([SprintId]) REFERENCES dbo.[TaskSprints] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskSprintAssignments] WITH CHECK ADD CONSTRAINT [FK_TaskSprintAssignments_Task] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TaskSubTasks] WITH CHECK ADD CONSTRAINT [FK_TaskSubTasks_Tasks] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TimeEntries] WITH CHECK ADD CONSTRAINT [FK_TimeEntries_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TimeEntries] WITH CHECK ADD CONSTRAINT [FK_TimeEntries_Developer] FOREIGN KEY ([DeveloperId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TimeEntries] WITH CHECK ADD CONSTRAINT [FK_TimeEntries_Product] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[TimeEntries] WITH CHECK ADD CONSTRAINT [FK_TimeEntries_Tasks] FOREIGN KEY ([TaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[BillingPayments] WITH CHECK ADD CONSTRAINT [FK_BillingPayments_Accounts] FOREIGN KEY ([AccountId]) REFERENCES dbo.[Accounts] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[BillingPayments] WITH CHECK ADD CONSTRAINT [FK_BillingPayments_Plans] FOREIGN KEY ([PlanId]) REFERENCES dbo.[Plans] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CartItems] WITH CHECK ADD CONSTRAINT [FK_CartItems_CheckoutSessions] FOREIGN KEY ([CartId]) REFERENCES dbo.[CheckoutSessions] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[OrderBillingSnapshots] WITH CHECK ADD CONSTRAINT [FK_OrderBillingSnapshots_Orders] FOREIGN KEY ([OrderId]) REFERENCES dbo.[Orders] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[OrderItems] WITH CHECK ADD CONSTRAINT [FK_OrderItems_Orders] FOREIGN KEY ([OrderId]) REFERENCES dbo.[Orders] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Orders] WITH CHECK ADD CONSTRAINT [FK_Orders_BillingProfiles] FOREIGN KEY ([BillingProfileId]) REFERENCES dbo.[BillingProfiles] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[PaymentCallbackEvents] WITH CHECK ADD CONSTRAINT [FK_PaymentCallbackEvents_Orders] FOREIGN KEY ([OrderId]) REFERENCES dbo.[Orders] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[PlanFeatures] WITH CHECK ADD CONSTRAINT [FK_PlanFeatures_Plans] FOREIGN KEY ([PlanId]) REFERENCES dbo.[Plans] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[PlanPrices] WITH CHECK ADD CONSTRAINT [FK_PlanPrices_Plans] FOREIGN KEY ([PlanId]) REFERENCES dbo.[Plans] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[SubscriptionEvents] WITH CHECK ADD CONSTRAINT [FK_SubscriptionEvents_Accounts] FOREIGN KEY ([AccountId]) REFERENCES dbo.[Accounts] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[SubscriptionEvents] WITH CHECK ADD CONSTRAINT [FK_SubscriptionEvents_Subscriptions] FOREIGN KEY ([SubscriptionId]) REFERENCES dbo.[Subscriptions] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Subscriptions] WITH CHECK ADD CONSTRAINT [FK_Subscriptions_Accounts] FOREIGN KEY ([AccountId]) REFERENCES dbo.[Accounts] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Subscriptions] WITH CHECK ADD CONSTRAINT [FK_Subscriptions_Plans] FOREIGN KEY ([PlanId]) REFERENCES dbo.[Plans] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatConversationPins] WITH CHECK ADD CONSTRAINT [FK_ChatConversationPins_ChatGroups] FOREIGN KEY ([ConversationId]) REFERENCES dbo.[ChatGroups] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatConversationPins] WITH CHECK ADD CONSTRAINT [FK_ChatConversationPins_Products] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatConversationPins] WITH CHECK ADD CONSTRAINT [FK_ChatConversationPins_Users] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatGroupMembers] WITH CHECK ADD CONSTRAINT [FK__ChatGroup__Group__6AEFE058] FOREIGN KEY ([GroupId]) REFERENCES dbo.[ChatGroups] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageMentions] WITH CHECK ADD CONSTRAINT [FK_ChatMessageMentions_Message] FOREIGN KEY ([MessageId]) REFERENCES dbo.[ChatMessages] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageMentions] WITH CHECK ADD CONSTRAINT [FK_ChatMessageMentions_User] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageReactions] WITH CHECK ADD CONSTRAINT [FK_ChatMessageReactions_Message] FOREIGN KEY ([MessageId]) REFERENCES dbo.[ChatMessages] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageReactions] WITH CHECK ADD CONSTRAINT [FK_ChatMessageReactions_User] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageReads] WITH CHECK ADD CONSTRAINT [FK_ChatMessageReads_Message] FOREIGN KEY ([ChatMessageId]) REFERENCES dbo.[ChatMessages] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessageReads] WITH CHECK ADD CONSTRAINT [FK_ChatMessageReads_User] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessages] WITH CHECK ADD CONSTRAINT [FK__ChatMessa__Group__6EC0713C] FOREIGN KEY ([GroupId]) REFERENCES dbo.[ChatGroups] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatMessages] WITH CHECK ADD CONSTRAINT [FK_ChatMessages_ReplyTo] FOREIGN KEY ([ReplyToMessageId]) REFERENCES dbo.[ChatMessages] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPollOptions] WITH CHECK ADD CONSTRAINT [FK__ChatPollO__PollI__789EE131] FOREIGN KEY ([PollId]) REFERENCES dbo.[ChatPolls] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPolls] WITH CHECK ADD CONSTRAINT [FK__ChatPolls__Creat__75C27486] FOREIGN KEY ([CreatedBy]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPolls] WITH CHECK ADD CONSTRAINT [FK__ChatPolls__Group__74CE504D] FOREIGN KEY ([GroupId]) REFERENCES dbo.[ChatGroups] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPollVotes] WITH CHECK ADD CONSTRAINT [FK__ChatPollV__Optio__041093DD] FOREIGN KEY ([OptionId]) REFERENCES dbo.[ChatPollOptions] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPollVotes] WITH CHECK ADD CONSTRAINT [FK__ChatPollV__PollI__031C6FA4] FOREIGN KEY ([PollId]) REFERENCES dbo.[ChatPolls] ([Id]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[ChatPollVotes] WITH CHECK ADD CONSTRAINT [FK__ChatPollV__UserI__0504B816] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Messages] WITH CHECK ADD CONSTRAINT [FK_Messages_Users] FOREIGN KEY ([User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEventNotes] WITH CHECK ADD CONSTRAINT [FK_CalendarEventNotes_Events] FOREIGN KEY ([CalendarEventId]) REFERENCES dbo.[CalendarEvents] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEventNotes] WITH CHECK ADD CONSTRAINT [FK_CalendarEventNotes_Users] FOREIGN KEY ([AuthorUserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEventParticipants] WITH CHECK ADD CONSTRAINT [FK_CalendarEventParticipants_Events] FOREIGN KEY ([CalendarEventId]) REFERENCES dbo.[CalendarEvents] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEventParticipants] WITH CHECK ADD CONSTRAINT [FK_CalendarEventParticipants_Users] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEventReminders] WITH CHECK ADD CONSTRAINT [FK_CalendarEventReminders_Events] FOREIGN KEY ([CalendarEventId]) REFERENCES dbo.[CalendarEvents] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEvents] WITH CHECK ADD CONSTRAINT [FK_CalendarEvents_Departments] FOREIGN KEY ([DepartmentId]) REFERENCES dbo.[Departments] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEvents] WITH CHECK ADD CONSTRAINT [FK_CalendarEvents_Products] FOREIGN KEY ([ProductId]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEvents] WITH CHECK ADD CONSTRAINT [FK_CalendarEvents_Tasks] FOREIGN KEY ([RelatedTaskId]) REFERENCES dbo.[Tasks] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CalendarEvents] WITH CHECK ADD CONSTRAINT [FK_CalendarEvents_Users_Owner] FOREIGN KEY ([OwnerUserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CDN_Files] WITH CHECK ADD CONSTRAINT [FK_CDN_Files_Deleter] FOREIGN KEY ([Deleted_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CDN_Files] WITH CHECK ADD CONSTRAINT [FK_CDN_Files_Products] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[CDN_Files] WITH CHECK ADD CONSTRAINT [FK_CDN_Files_Uploader] FOREIGN KEY ([Uploaded_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Invitations] WITH CHECK ADD CONSTRAINT [FK_ProductInvitations_InvitedBy] FOREIGN KEY ([Invited_By_User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Invitations] WITH CHECK ADD CONSTRAINT [FK_ProductInvitations_InvitedUser] FOREIGN KEY ([Invited_User_ID]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Invitations] WITH CHECK ADD CONSTRAINT [FK_ProductInvitations_Product] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE CASCADE ON UPDATE NO ACTION;
ALTER TABLE dbo.[Product_Invitations] WITH CHECK ADD CONSTRAINT [FK_ProductInvitations_ProductRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES dbo.[ProductRoles] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[User_Availability_Preferences] WITH CHECK ADD CONSTRAINT [FK_User_Availability_Preferences_Users] FOREIGN KEY ([UserId]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Ticket_Attachments] WITH CHECK ADD CONSTRAINT [FK__Support_T__Creat__28ED12D1] FOREIGN KEY ([Created_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Ticket_Attachments] WITH CHECK ADD CONSTRAINT [FK__Support_T__Ticke__27F8EE98] FOREIGN KEY ([Ticket_ID]) REFERENCES dbo.[Support_Tickets] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Ticket_History] WITH CHECK ADD CONSTRAINT [FK_Support_Ticket_History_Ticket] FOREIGN KEY ([Ticket_ID]) REFERENCES dbo.[Support_Tickets] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Ticket_Responses] WITH CHECK ADD CONSTRAINT [FK__Support_T__Creat__2334397B] FOREIGN KEY ([Created_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Ticket_Responses] WITH CHECK ADD CONSTRAINT [FK__Support_T__Ticke__22401542] FOREIGN KEY ([Ticket_ID]) REFERENCES dbo.[Support_Tickets] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Tickets] WITH CHECK ADD CONSTRAINT [FK__Support_T__Assig__1D7B6025] FOREIGN KEY ([Assigned_To]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Tickets] WITH CHECK ADD CONSTRAINT [FK__Support_T__Creat__1C873BEC] FOREIGN KEY ([Created_By]) REFERENCES dbo.[Users] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Tickets] WITH CHECK ADD CONSTRAINT [FK__Support_T__Produ__1B9317B3] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[Support_Tickets] WITH CHECK ADD CONSTRAINT [FK_Tickets_LastExecution] FOREIGN KEY ([LastAutomationExecutionId]) REFERENCES dbo.[AutomationExecutions] ([Id]) ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.[AutomationExecutions] WITH CHECK ADD CONSTRAINT [FK__Automatio__Produ__2116E6DF] FOREIGN KEY ([Product_ID]) REFERENCES dbo.[Products] ([ID]) ON DELETE NO ACTION ON UPDATE NO ACTION;
CREATE TABLE dbo.SupportTicketTaskLinks (
 Id int IDENTITY(1,1) NOT NULL PRIMARY KEY, ProductId int NOT NULL, TicketId int NOT NULL, TaskId int NOT NULL,
 CreatedAt datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),CreatedBy int NOT NULL,IsDeleted bit NOT NULL DEFAULT 0,
 DeletedAt datetime2(7) NULL,DeletedBy int NULL);
CREATE UNIQUE INDEX UX_SupportTicketTaskLinks_Identity ON dbo.SupportTicketTaskLinks(ProductId,TicketId,TaskId);
CREATE UNIQUE INDEX UX_SupportTicketTaskLinks_Active ON dbo.SupportTicketTaskLinks(TicketId,TaskId) WHERE IsDeleted=0;
CREATE INDEX IX_SupportTicketTaskLinks_Ticket ON dbo.SupportTicketTaskLinks(ProductId,TicketId,IsDeleted);
CREATE INDEX IX_SupportTicketTaskLinks_Task ON dbo.SupportTicketTaskLinks(TaskId,IsDeleted);
ALTER TABLE dbo.SupportTicketTaskLinks ADD FOREIGN KEY(ProductId) REFERENCES dbo.Products(ID);
ALTER TABLE dbo.SupportTicketTaskLinks ADD FOREIGN KEY(TicketId) REFERENCES dbo.Support_Tickets(ID);
ALTER TABLE dbo.SupportTicketTaskLinks ADD FOREIGN KEY(TaskId) REFERENCES dbo.Tasks(Id);
ALTER TABLE dbo.SupportTicketTaskLinks ADD FOREIGN KEY(CreatedBy) REFERENCES dbo.Users(ID);