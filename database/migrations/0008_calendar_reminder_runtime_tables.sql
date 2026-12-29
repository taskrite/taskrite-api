SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.CalendarEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarEvents
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarEvents PRIMARY KEY,
        ProductId INT NOT NULL,
        OwnerUserId INT NOT NULL,
        DepartmentId INT NULL,
        RelatedTaskId INT NULL,
        Title NVARCHAR(300) NOT NULL,
        [Description] NVARCHAR(MAX) NULL,
        StartDateTime DATETIME2(0) NOT NULL,
        EndDateTime DATETIME2(0) NOT NULL,
        AllDay BIT NOT NULL CONSTRAINT DF_CalendarEvents_AllDay DEFAULT (0),
        EventType NVARCHAR(80) NOT NULL CONSTRAINT DF_CalendarEvents_EventType DEFAULT (N'Meeting'),
        Visibility NVARCHAR(80) NOT NULL CONSTRAINT DF_CalendarEvents_Visibility DEFAULT (N'Private'),
        [Location] NVARCHAR(500) NULL,
        MeetingUrl NVARCHAR(1000) NULL,
        ReminderMinutes INT NULL,
        Color NVARCHAR(40) NULL,
        [Priority] NVARCHAR(40) NULL,
        [Status] NVARCHAR(40) NULL,
        RecurrenceRule NVARCHAR(1000) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_CalendarEvents_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CreatedBy INT NULL,
        UpdatedBy INT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_CalendarEvents_IsDeleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.CalendarEventParticipants', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarEventParticipants
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarEventParticipants PRIMARY KEY,
        CalendarEventId INT NOT NULL,
        UserId INT NOT NULL,
        InvitationStatus NVARCHAR(40) NOT NULL CONSTRAINT DF_CalendarEventParticipants_InvitationStatus DEFAULT (N'Pending'),
        IsOrganizer BIT NOT NULL CONSTRAINT DF_CalendarEventParticipants_IsOrganizer DEFAULT (0),
        RespondedAt DATETIME2(0) NULL,
        ResponseNote NVARCHAR(1000) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_CalendarEventParticipants_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CreatedBy INT NULL,
        UpdatedBy INT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_CalendarEventParticipants_IsDeleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.CalendarEventNotes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarEventNotes
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarEventNotes PRIMARY KEY,
        CalendarEventId INT NOT NULL,
        AuthorUserId INT NOT NULL,
        Note NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_CalendarEventNotes_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CreatedBy INT NULL,
        UpdatedBy INT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_CalendarEventNotes_IsDeleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.CalendarEventReminders', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarEventReminders
    (
        Id INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarEventReminders PRIMARY KEY,
        CalendarEventId INT NOT NULL,
        ReminderMinutes INT NOT NULL,
        LastTriggeredAt DATETIME2(0) NULL,
        CreatedAt DATETIME2(0) NOT NULL CONSTRAINT DF_CalendarEventReminders_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2(0) NULL,
        CreatedBy INT NULL,
        UpdatedBy INT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_CalendarEventReminders_IsDeleted DEFAULT (0)
    );
END;
GO

IF OBJECT_ID(N'dbo.CalendarEventReminderDeliveries', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarEventReminderDeliveries
    (
        Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalendarEventReminderDeliveries PRIMARY KEY,
        CalendarEventId INT NOT NULL,
        UserId INT NOT NULL,
        DeliveryType NVARCHAR(40) NOT NULL,
        ReminderMinutes INT NOT NULL,
        ReminderAtUtc DATETIME2(0) NOT NULL,
        [Status] NVARCHAR(40) NOT NULL CONSTRAINT DF_CalendarEventReminderDeliveries_Status DEFAULT (N'Pending'),
        RetryCount INT NOT NULL CONSTRAINT DF_CalendarEventReminderDeliveries_RetryCount DEFAULT (0),
        LastError NVARCHAR(1000) NULL,
        SentAtUtc DATETIME2(0) NULL,
        NotificationSentAtUtc DATETIME2(0) NULL,
        EmailSentAtUtc DATETIME2(0) NULL,
        CreatedAtUtc DATETIME2(0) NOT NULL CONSTRAINT DF_CalendarEventReminderDeliveries_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2(0) NULL,
        CreatedBy INT NULL,
        UpdatedBy INT NULL,
        IsDeleted BIT NOT NULL CONSTRAINT DF_CalendarEventReminderDeliveries_IsDeleted DEFAULT (0)
    );
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CalendarEvents_Product_Date'
      AND object_id = OBJECT_ID(N'dbo.CalendarEvents')
)
BEGIN
    CREATE INDEX IX_CalendarEvents_Product_Date
        ON dbo.CalendarEvents(ProductId, StartDateTime, EndDateTime)
        INCLUDE (OwnerUserId, Visibility, IsDeleted);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_CalendarEventParticipants_Event_User'
      AND object_id = OBJECT_ID(N'dbo.CalendarEventParticipants')
)
BEGIN
    CREATE UNIQUE INDEX UX_CalendarEventParticipants_Event_User
        ON dbo.CalendarEventParticipants(CalendarEventId, UserId);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CalendarEventReminderDeliveries_Due'
      AND object_id = OBJECT_ID(N'dbo.CalendarEventReminderDeliveries')
)
BEGIN
    CREATE INDEX IX_CalendarEventReminderDeliveries_Due
        ON dbo.CalendarEventReminderDeliveries([Status], IsDeleted, ReminderAtUtc, Id)
        INCLUDE (CalendarEventId, UserId, DeliveryType, ReminderMinutes, RetryCount);
END;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_CalendarEventReminderDeliveries_Event_User_Type'
      AND object_id = OBJECT_ID(N'dbo.CalendarEventReminderDeliveries')
)
BEGIN
    CREATE UNIQUE INDEX UX_CalendarEventReminderDeliveries_Event_User_Type
        ON dbo.CalendarEventReminderDeliveries(CalendarEventId, UserId, DeliveryType)
        WHERE IsDeleted = 0;
END;
GO
