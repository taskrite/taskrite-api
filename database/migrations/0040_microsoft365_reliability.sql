-- Forward-only source. Owner applies after 0037,0038,0039; never executed by the coding agent.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SupportMailOrganizationConfigurations','U') IS NULL THROW 50400, '0039 is required before 0040.', 1;
IF COL_LENGTH('dbo.SupportMailboxes','ConsecutiveFailures') IS NULL
BEGIN
 ALTER TABLE dbo.SupportMailboxes ADD ConsecutiveFailures int NOT NULL CONSTRAINT DF_SupportMailFailures DEFAULT 0,
  CircuitUntil datetimeoffset NULL,LastErrorCode varchar(80) NULL;
 EXEC('ALTER TABLE dbo.SupportMailboxes ADD CONSTRAINT CK_SupportMailFailureCount CHECK(ConsecutiveFailures BETWEEN 0 AND 30)');
END;
IF COL_LENGTH('dbo.SupportMailOrganizationConfigurations','AuditConsecutiveFailures') IS NULL
BEGIN
 ALTER TABLE dbo.SupportMailOrganizationConfigurations ADD AuditConsecutiveFailures int NOT NULL CONSTRAINT DF_SupportMailAuditFailures DEFAULT 0;
 EXEC('ALTER TABLE dbo.SupportMailOrganizationConfigurations ADD CONSTRAINT CK_SupportMailAuditFailureCount CHECK(AuditConsecutiveFailures BETWEEN 0 AND 30)');
 CREATE INDEX IX_SupportMailAuditReceipt ON dbo.SupportMailSecurityEvidence(ConnectionId,ReportHash) INCLUDE(ConfigurationVersion);
END;
COMMIT;
