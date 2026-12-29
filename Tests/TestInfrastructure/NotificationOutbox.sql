-- TEST ONLY. Executed by CurrentRuntimeFixture after signed Docker admission,
-- actual SQL hostname, run, nonce and owned catalog verification. Not a migration.
DECLARE @Run nvarchar(32)=CONVERT(nvarchar(32),(SELECT value FROM sys.extended_properties WHERE class=0 AND name=N'TaskRiteTestRun'));
IF @Run IS NULL OR DB_NAME()<>N'TaskRite_Docker_'+@Run+N'_Test'
 THROW 51100,'Owned signed fixture catalog required.',1;
-- Databases built by the migrations already have the table from 0087.
IF OBJECT_ID(N'dbo.NotificationOutboxV1',N'U') IS NULL
BEGIN
CREATE TABLE dbo.NotificationOutboxV1(
 EventId uniqueidentifier NOT NULL,
 DedupKey binary(32) NOT NULL,
 EventType nvarchar(40) NOT NULL,
 SchemaVersion int NOT NULL,
 AccountId int NOT NULL,
 ProductId int NOT NULL,
 AggregateId int NOT NULL,
 OperationId nvarchar(128) NOT NULL,
 Payload nvarchar(max) NOT NULL,
 PayloadHash binary(32) NOT NULL,
 CreatedAt datetime2(7) NOT NULL,
 AvailableAt datetime2(7) NOT NULL,
 State tinyint NOT NULL,
 AttemptCount int NOT NULL,
 LeaseOwner uniqueidentifier NULL,
 LeaseUntil datetime2(7) NULL,
 LeaseGeneration bigint NOT NULL,
 LastErrorCode varchar(64) NULL,
 CompletedAt datetime2(7) NULL,
 CorrelationId uniqueidentifier NOT NULL,
 CONSTRAINT PK_NotificationOutboxV1 PRIMARY KEY CLUSTERED(EventId),
 CONSTRAINT CK_NotificationOutboxV1_State CHECK(State>=0 AND State<=3),
 CONSTRAINT CK_NotificationOutboxV1_Attempts CHECK(AttemptCount>=0 AND LeaseGeneration>=0),
 CONSTRAINT CK_NotificationOutboxV1_Scope CHECK(AccountId>0 AND ProductId>0 AND AggregateId>0 AND SchemaVersion=1)
);
CREATE UNIQUE INDEX UX_NotificationOutboxV1_Dedup ON dbo.NotificationOutboxV1(DedupKey);
CREATE INDEX IX_NotificationOutboxV1_Due ON dbo.NotificationOutboxV1(State,AvailableAt,CreatedAt);
END;
-- No cleanup/DROP/replay/retention job. Event identity and receipts must survive recovery.
