IF OBJECT_ID('dbo.EmailDeliveryAttempts','U') IS NULL
BEGIN
    CREATE TABLE dbo.EmailDeliveryAttempts
    (
        Kind nvarchar(32) NOT NULL,
        EntityId int NOT NULL,
        AttemptId uniqueidentifier NOT NULL,
        State nvarchar(16) NOT NULL,
        WindowStartedAtUtc datetime2 NOT NULL,
        RequestCount int NOT NULL,
        LastRequestedAtUtc datetime2 NOT NULL,
        LeaseUntilUtc datetime2 NULL,
        UpdatedAtUtc datetime2 NOT NULL,
        CONSTRAINT PK_EmailDeliveryAttempts PRIMARY KEY(Kind,EntityId),
        CONSTRAINT CK_EmailDeliveryAttempts_State CHECK(State IN ('pending','queued','sending','sent','failed'))
    );
END;
