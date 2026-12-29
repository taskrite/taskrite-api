-- Additive Calendar delivery lease contract. No legacy migration/history replay.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.CalendarEventReminderDeliveries', N'U') IS NULL
    THROW 51032, 'Calendar reminder base table is required.', 1;
IF OBJECT_ID(N'dbo.CalendarReminderClaimsV1', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalendarReminderClaimsV1 (
        DeliveryId bigint NOT NULL CONSTRAINT PK_CalendarReminderClaimsV1 PRIMARY KEY,
        ClaimId uniqueidentifier NULL,
        LeaseUntilUtc datetime2(7) NULL,
        NextAttemptAtUtc datetime2(7) NULL,
        NotificationMessageId uniqueidentifier NOT NULL CONSTRAINT DF_CalendarClaims_Notification DEFAULT NEWID(),
        EmailMessageId uniqueidentifier NOT NULL CONSTRAINT DF_CalendarClaims_Email DEFAULT NEWID(),
        EmailDispatchState varchar(16) NOT NULL CONSTRAINT DF_CalendarClaims_EmailState DEFAULT 'NotStarted',
        CONSTRAINT CK_CalendarClaims_EmailState CHECK (EmailDispatchState IN ('NotStarted','Started','Sent','Unknown'))
    );
END;
COMMIT;
