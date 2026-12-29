-- Forward-only source. Owner applies after 0042; never executed by the agent.
-- Customer application settings are product/account-bound; no plaintext credentials.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.SupportMailOrganizationConfigurations',N'U') IS NULL
 OR OBJECT_ID(N'dbo.SupportCannedResponses',N'U') IS NULL
 OR COL_LENGTH(N'dbo.SupportMailOutbox',N'SignatureText') IS NULL
BEGIN
 ;THROW 50430,'Microsoft 365 migrations 0037 through 0042 must complete first.',1;
END;
IF OBJECT_ID(N'dbo.SupportMailApplications',N'U') IS NULL
BEGIN
 CREATE TABLE dbo.SupportMailApplications(
  Id uniqueidentifier NOT NULL CONSTRAINT PK_SupportMailApplications PRIMARY KEY,
  AccountId int NOT NULL, ProductId int NOT NULL REFERENCES dbo.Products(ID),
  TenantId uniqueidentifier NOT NULL,ClientId uniqueidentifier NOT NULL,
  SecretCipher nvarchar(max) NULL,RuntimeCertificateCipher nvarchar(max) NULL,
  Enabled bit NOT NULL,Version bigint NOT NULL,UpdatedBy int NOT NULL,
  UpdatedAt datetimeoffset NOT NULL CONSTRAINT DF_SupportMailApplicationsUpdated DEFAULT SYSDATETIMEOFFSET(),
  CONSTRAINT UQ_SupportMailApplicationsProduct UNIQUE(ProductId),
  CONSTRAINT CK_SupportMailApplicationsVersion CHECK(Version>0),
  CONSTRAINT CK_SupportMailApplicationsSecret CHECK(Enabled=0 OR SecretCipher IS NOT NULL)
 );
END;
IF COL_LENGTH(N'dbo.SupportMailOAuthStates',N'ApplicationId') IS NULL
 ALTER TABLE dbo.SupportMailOAuthStates ADD ApplicationId uniqueidentifier NULL,ApplicationVersion bigint NULL,ExpectedTenantId uniqueidentifier NULL;
IF COL_LENGTH(N'dbo.SupportMailConnections',N'ApplicationId') IS NULL
 ALTER TABLE dbo.SupportMailConnections ADD ApplicationId uniqueidentifier NULL,ApplicationVersion bigint NULL;
IF COL_LENGTH(N'dbo.SupportMailOrganizationOAuthStates',N'ApplicationId') IS NULL
 ALTER TABLE dbo.SupportMailOrganizationOAuthStates ADD ApplicationId uniqueidentifier NULL,ApplicationVersion bigint NULL;
COMMIT;
