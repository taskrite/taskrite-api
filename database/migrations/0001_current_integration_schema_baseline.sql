SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Users
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
        Username NVARCHAR(100) NOT NULL,
        [Password] NVARCHAR(256) NOT NULL,
        Mail NVARCHAR(256) NOT NULL,
        Role_ID INT NULL,
        Is_Active BIT NOT NULL CONSTRAINT DF_Users_Is_Active DEFAULT (1),
        Is_Delete BIT NOT NULL CONSTRAINT DF_Users_Is_Delete DEFAULT (0),
        Insert_Datetime DATETIME2(0) NOT NULL CONSTRAINT DF_Users_Insert_Datetime DEFAULT SYSUTCDATETIME(),
        [Name] NVARCHAR(100) NULL,
        Surname NVARCHAR(100) NULL,
        IsEmailVerified BIT NOT NULL CONSTRAINT DF_Users_IsEmailVerified DEFAULT (0)
    );

    CREATE UNIQUE INDEX UX_Users_Username_Active ON dbo.Users(Username) WHERE Is_Delete = 0;
END;
GO

IF OBJECT_ID(N'dbo.User_Profiles', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.User_Profiles
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_User_Profiles PRIMARY KEY,
        User_ID INT NOT NULL,
        [Name] NVARCHAR(100) NULL,
        Surname NVARCHAR(100) NULL,
        Mail NVARCHAR(256) NULL,
        AvatarUrl NVARCHAR(500) NULL,
        CONSTRAINT FK_User_Profiles_Users FOREIGN KEY (User_ID) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.Accounts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Accounts
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Accounts PRIMARY KEY,
        [Name] NVARCHAR(200) NOT NULL,
        Slug NVARCHAR(200) NOT NULL,
        OwnerUserId INT NOT NULL,
        DeploymentType NVARCHAR(50) NOT NULL,
        [Status] NVARCHAR(50) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_Accounts_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Accounts_Owner FOREIGN KEY (OwnerUserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.AccountUsers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccountUsers
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccountUsers PRIMARY KEY,
        AccountId INT NOT NULL,
        UserId INT NOT NULL,
        [Role] NVARCHAR(50) NOT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_AccountUsers_IsDeleted DEFAULT (0),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_AccountUsers_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_AccountUsers_Accounts FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id),
        CONSTRAINT FK_AccountUsers_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.Products', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Products
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Products PRIMARY KEY,
        [Name] NVARCHAR(200) NOT NULL,
        [Description] NVARCHAR(MAX) NULL,
        Owner_User_ID INT NOT NULL,
        Manager_User_ID INT NOT NULL,
        [Status] INT NOT NULL,
        AccountId INT NULL,
        CONSTRAINT FK_Products_Owner FOREIGN KEY (Owner_User_ID) REFERENCES dbo.Users(ID),
        CONSTRAINT FK_Products_Manager FOREIGN KEY (Manager_User_ID) REFERENCES dbo.Users(ID),
        CONSTRAINT FK_Products_Accounts FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(Id)
    );
END;
GO

IF OBJECT_ID(N'dbo.ProductRoles', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductRoles
    (
        Id INT NOT NULL CONSTRAINT PK_ProductRoles PRIMARY KEY,
        [Key] NVARCHAR(64) NOT NULL CONSTRAINT UQ_ProductRoles_Key UNIQUE,
        [Name] NVARCHAR(100) NOT NULL CONSTRAINT UQ_ProductRoles_Name UNIQUE,
        [Description] NVARCHAR(400) NULL,
        CanManageMembers BIT NOT NULL CONSTRAINT DF_ProductRoles_CanManageMembers DEFAULT (0),
        CanAccessDeliveryControl BIT NOT NULL CONSTRAINT DF_ProductRoles_CanAccessDeliveryControl DEFAULT (0),
        CanAccessBilling BIT NOT NULL CONSTRAINT DF_ProductRoles_CanAccessBilling DEFAULT (0),
        SortOrder INT NOT NULL CONSTRAINT DF_ProductRoles_SortOrder DEFAULT (0),
        IsActive BIT NOT NULL CONSTRAINT DF_ProductRoles_IsActive DEFAULT (1),
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ProductRoles_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;
GO

IF OBJECT_ID(N'dbo.Product_Users', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Product_Users
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product_Users PRIMARY KEY,
        Product_ID INT NOT NULL,
        User_ID INT NOT NULL,
        IS_DELETED BIT NOT NULL CONSTRAINT DF_Product_Users_IS_DELETED DEFAULT (0),
        RoleId INT NOT NULL,
        CONSTRAINT FK_Product_Users_Products FOREIGN KEY (Product_ID) REFERENCES dbo.Products(ID),
        CONSTRAINT FK_Product_Users_Users FOREIGN KEY (User_ID) REFERENCES dbo.Users(ID),
        CONSTRAINT FK_Product_Users_ProductRoles FOREIGN KEY (RoleId) REFERENCES dbo.ProductRoles(Id)
    );
END;
GO

IF OBJECT_ID(N'dbo.Product_User_Permissions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Product_User_Permissions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product_User_Permissions PRIMARY KEY,
        Product_ID INT NOT NULL,
        User_ID INT NOT NULL,
        Can_Delete_Tasks BIT NOT NULL CONSTRAINT DF_Product_User_Permissions_Can_Delete_Tasks DEFAULT (0),
        Can_Manage_Sprints BIT NOT NULL CONSTRAINT DF_Product_User_Permissions_Can_Manage_Sprints DEFAULT (0),
        Can_Edit_Other_Tasks BIT NOT NULL CONSTRAINT DF_Product_User_Permissions_Can_Edit_Other_Tasks DEFAULT (0),
        Can_Access_Delivery_Control BIT NOT NULL CONSTRAINT DF_Product_User_Permissions_Can_Access_Delivery_Control DEFAULT (0),
        Can_Assign_Support_Tickets BIT NOT NULL CONSTRAINT DF_Product_User_Permissions_Can_Assign_Support_Tickets DEFAULT (0),
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Product_User_Permissions_Created_At DEFAULT SYSUTCDATETIME(),
        Updated_At DATETIME2(0) NULL,
        CONSTRAINT UX_Product_User_Permissions_Product_User UNIQUE (Product_ID, User_ID),
        CONSTRAINT FK_Product_User_Permissions_Products FOREIGN KEY (Product_ID) REFERENCES dbo.Products(ID),
        CONSTRAINT FK_Product_User_Permissions_Users FOREIGN KEY (User_ID) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatGroups', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatGroups
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroups PRIMARY KEY,
        [Name] NVARCHAR(200) NOT NULL,
        ProductId INT NOT NULL,
        CreatedBy INT NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatGroups_CreatedAt DEFAULT SYSUTCDATETIME(),
        IsActive BIT NOT NULL CONSTRAINT DF_ChatGroups_IsActive DEFAULT (1),
        IsGroup BIT NOT NULL CONSTRAINT DF_ChatGroups_IsGroup DEFAULT (1),
        PhotoUrl NVARCHAR(500) NULL,
        CONSTRAINT FK_ChatGroups_Products FOREIGN KEY (ProductId) REFERENCES dbo.Products(ID),
        CONSTRAINT FK_ChatGroups_CreatedBy FOREIGN KEY (CreatedBy) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatGroupMembers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatGroupMembers
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroupMembers PRIMARY KEY,
        GroupId INT NOT NULL,
        UserId INT NOT NULL,
        JoinedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatGroupMembers_JoinedAt DEFAULT SYSUTCDATETIME(),
        IsAdmin BIT NOT NULL CONSTRAINT DF_ChatGroupMembers_IsAdmin DEFAULT (0),
        CONSTRAINT FK_ChatGroupMembers_Groups FOREIGN KEY (GroupId) REFERENCES dbo.ChatGroups(Id),
        CONSTRAINT FK_ChatGroupMembers_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatMessages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatMessages
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatMessages PRIMARY KEY,
        GroupId INT NOT NULL,
        UserId INT NOT NULL,
        [Message] NVARCHAR(MAX) NOT NULL,
        SentAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatMessages_SentAt DEFAULT SYSUTCDATETIME(),
        ReplyToMessageId INT NULL,
        CONSTRAINT FK_ChatMessages_Groups FOREIGN KEY (GroupId) REFERENCES dbo.ChatGroups(Id),
        CONSTRAINT FK_ChatMessages_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatMessageReads', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatMessageReads
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatMessageReads PRIMARY KEY,
        ChatMessageId INT NOT NULL,
        UserId INT NOT NULL,
        ReadAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatMessageReads_ReadAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ChatMessageReads_Messages FOREIGN KEY (ChatMessageId) REFERENCES dbo.ChatMessages(Id),
        CONSTRAINT FK_ChatMessageReads_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatMessageMentions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatMessageMentions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatMessageMentions PRIMARY KEY,
        MessageId INT NOT NULL,
        UserId INT NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatMessageMentions_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ChatMessageMentions_Messages FOREIGN KEY (MessageId) REFERENCES dbo.ChatMessages(Id),
        CONSTRAINT FK_ChatMessageMentions_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatMessageReactions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatMessageReactions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatMessageReactions PRIMARY KEY,
        MessageId INT NOT NULL,
        UserId INT NOT NULL,
        Emoji NVARCHAR(32) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatMessageReactions_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ChatMessageReactions_Messages FOREIGN KEY (MessageId) REFERENCES dbo.ChatMessages(Id),
        CONSTRAINT FK_ChatMessageReactions_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatConversationPins', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatConversationPins
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatConversationPins PRIMARY KEY,
        ProductId INT NOT NULL,
        UserId INT NOT NULL,
        ConversationId INT NOT NULL,
        SortOrder INT NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatConversationPins_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatConversationPins_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CreatedBy INT NOT NULL,
        UpdatedBy INT NOT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_ChatConversationPins_IsDeleted DEFAULT (0),
        CONSTRAINT FK_ChatConversationPins_Products FOREIGN KEY (ProductId) REFERENCES dbo.Products(ID),
        CONSTRAINT FK_ChatConversationPins_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID),
        CONSTRAINT FK_ChatConversationPins_Groups FOREIGN KEY (ConversationId) REFERENCES dbo.ChatGroups(Id)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatPolls', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatPolls
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatPolls PRIMARY KEY,
        GroupId INT NOT NULL,
        CreatedBy INT NOT NULL,
        Question NVARCHAR(500) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatPolls_CreatedAt DEFAULT SYSUTCDATETIME(),
        ExpiresAt DATETIME2(0) NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_ChatPolls_IsActive DEFAULT (1),
        CONSTRAINT FK_ChatPolls_Groups FOREIGN KEY (GroupId) REFERENCES dbo.ChatGroups(Id),
        CONSTRAINT FK_ChatPolls_Users FOREIGN KEY (CreatedBy) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatPollOptions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatPollOptions
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatPollOptions PRIMARY KEY,
        PollId INT NOT NULL,
        OptionText NVARCHAR(300) NOT NULL,
        DisplayOrder INT NOT NULL,
        CONSTRAINT FK_ChatPollOptions_Polls FOREIGN KEY (PollId) REFERENCES dbo.ChatPolls(Id)
    );
END;
GO

IF OBJECT_ID(N'dbo.ChatPollVotes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ChatPollVotes
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatPollVotes PRIMARY KEY,
        PollId INT NOT NULL,
        OptionId INT NOT NULL,
        UserId INT NOT NULL,
        VotedAt DATETIME2(0) NOT NULL CONSTRAINT DF_ChatPollVotes_VotedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ChatPollVotes_Polls FOREIGN KEY (PollId) REFERENCES dbo.ChatPolls(Id),
        CONSTRAINT FK_ChatPollVotes_Options FOREIGN KEY (OptionId) REFERENCES dbo.ChatPollOptions(Id),
        CONSTRAINT FK_ChatPollVotes_Users FOREIGN KEY (UserId) REFERENCES dbo.Users(ID)
    );
END;
GO

IF OBJECT_ID(N'dbo.Tasks', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Tasks
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Tasks PRIMARY KEY,
        ProductId INT NOT NULL,
        AssigneeId INT NULL,
        Title NVARCHAR(300) NOT NULL,
        [Priority] NVARCHAR(50) NULL,
        DueDate DATETIME2(0) NULL,
        [Status] NVARCHAR(100) NULL,
        Assignee NVARCHAR(200) NULL,
        ProductColumnId INT NULL,
        IsDeleted BIT NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.ProductColumns', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductColumns
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProductColumns PRIMARY KEY,
        ProductId INT NOT NULL,
        ColumnName NVARCHAR(100) NOT NULL
    );
END;
GO

IF OBJECT_ID(N'dbo.Departments', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Departments
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Departments PRIMARY KEY,
        Product_ID INT NOT NULL,
        [Name] NVARCHAR(200) NOT NULL,
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Departments_Is_Deleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.Department_Users', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Department_Users
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Department_Users PRIMARY KEY,
        Department_ID INT NOT NULL,
        User_ID INT NOT NULL,
        Is_Deleted BIT NOT NULL CONSTRAINT DF_Department_Users_Is_Deleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.Support_Tickets', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Support_Tickets
    (
        ID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Support_Tickets PRIMARY KEY,
        Product_ID INT NOT NULL,
        Title NVARCHAR(300) NOT NULL,
        [Description] NVARCHAR(MAX) NULL,
        [Status] NVARCHAR(50) NULL,
        [Priority] NVARCHAR(50) NULL,
        From_Department INT NULL,
        To_Department INT NULL,
        Created_By INT NOT NULL,
        Assigned_To INT NULL,
        Created_At DATETIME2(0) NOT NULL CONSTRAINT DF_Support_Tickets_Created_At DEFAULT SYSUTCDATETIME(),
        Updated_At DATETIME2(0) NULL,
        Is_Deleted BIT NULL
    );
END;
GO
