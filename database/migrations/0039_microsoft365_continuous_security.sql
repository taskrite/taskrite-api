-- Source only. Requires 0037 then 0038; application owner applies with the project's migration runner.
-- No historical approval is promoted to continuously verified security by this migration.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.SupportMailConnections','ConnectionKind') IS NULL
 THROW 50390, '0037 and 0038 must complete before 0039.', 1;
IF OBJECT_ID('dbo.SupportMailOrganizationConfigurations','U') IS NULL
BEGIN
 CREATE TABLE dbo.SupportMailOrganizationConfigurations(
  ConnectionId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.SupportMailConnections(Id),
  RuntimeClientId uniqueidentifier NOT NULL,ServicePrincipalId uniqueidentifier NOT NULL,TenantDomain nvarchar(100) NOT NULL,
  CertificateKeyId varchar(40) NOT NULL,CertificateHash binary(32) NOT NULL,
  RequestedMailboxes nvarchar(max) NOT NULL,NegativeMailboxId uniqueidentifier NOT NULL,
  Version bigint NOT NULL DEFAULT 1,ConfigurationHash binary(32) NOT NULL,
  IdentityVerifiedAt datetimeoffset NULL,MicrosoftActorId uniqueidentifier NULL,InitialApprovedAt datetimeoffset NULL,
  EvidenceVersion bigint NOT NULL DEFAULT 0,SecurityStatus varchar(40) NOT NULL DEFAULT 'RevalidationRequired',
  LastSecurityVerifiedAt datetimeoffset NULL,SecurityExpiresAt datetimeoffset NULL,NextSecurityCheckAt datetimeoffset NULL,
  AuditLeaseId uniqueidentifier NULL,AuditLeaseUntil datetimeoffset NULL,
  HealthStatus varchar(40) NOT NULL DEFAULT 'Paused',LastHealthVerifiedAt datetimeoffset NULL,NextHealthAt datetimeoffset NULL,
  HealthLeaseId uniqueidentifier NULL,HealthLeaseUntil datetimeoffset NULL,LastCode varchar(80) NULL,
  CONSTRAINT CK_SupportMailRequestedMailboxes CHECK(ISJSON(RequestedMailboxes)=1),
  CONSTRAINT CK_SupportMailSecurityStatus CHECK(SecurityStatus IN ('Healthy','RevalidationRequired','ConfigurationChanged','AccessDenied','Paused')),
  CONSTRAINT CK_SupportMailHealthStatus CHECK(HealthStatus IN ('Healthy','Degraded','RevalidationRequired','AccessDenied','CredentialExpired','ConfigurationChanged','Paused'))
 );
 CREATE INDEX IX_SupportMailOrganizationAuditDue ON dbo.SupportMailOrganizationConfigurations(NextSecurityCheckAt,AuditLeaseUntil);
 CREATE INDEX IX_SupportMailOrganizationHealthDue ON dbo.SupportMailOrganizationConfigurations(NextHealthAt,HealthLeaseUntil);
 CREATE TABLE dbo.SupportMailSecurityEvidence(
  Id bigint IDENTITY PRIMARY KEY,ConnectionId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailConnections(Id),
  ConfigurationVersion bigint NOT NULL,EvidenceVersion bigint NOT NULL,ReportHash binary(32) NOT NULL,
  VerifiedAt datetimeoffset NOT NULL,ExpiresAt datetimeoffset NOT NULL,Outcome varchar(40) NOT NULL,
  CONSTRAINT UQ_SupportMailSecurityEvidence UNIQUE(ConnectionId,EvidenceVersion)
 );
 CREATE TABLE dbo.SupportMailOrganizationOAuthStates(
  Id uniqueidentifier NOT NULL PRIMARY KEY,ConnectionId uniqueidentifier NOT NULL REFERENCES dbo.SupportMailConnections(Id),
  StateHash binary(32) NOT NULL UNIQUE,UserId int NOT NULL,SessionId uniqueidentifier NOT NULL,SessionExpires bigint NOT NULL,
  AccountId int NOT NULL,ProductId int NOT NULL,TenantId uniqueidentifier NOT NULL,ConfigurationVersion bigint NOT NULL,
  NonceHash binary(32) NOT NULL,VerifierCipher nvarchar(max) NOT NULL,ExpiresAt datetimeoffset NOT NULL,ConsumedAt datetimeoffset NULL
 );
 CREATE TABLE dbo.SupportMailAuditRequestNonces(Nonce uniqueidentifier NOT NULL PRIMARY KEY,ExpiresAt datetimeoffset NOT NULL);
END;
COMMIT;
