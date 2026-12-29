-- TEST-ONLY provisioning of existing opt-in runtime contracts, after signed
-- target/run/nonce verification. Not a production migration or baseline adoption.
IF NOT EXISTS(SELECT 1 FROM sys.schemas WHERE name=N'Messaging') EXEC(N'CREATE SCHEMA Messaging');
IF OBJECT_ID(N'Messaging.ProcessedMessages',N'U') IS NULL
 CREATE TABLE Messaging.ProcessedMessages(MessageId uniqueidentifier NOT NULL,MessageType nvarchar(150) NOT NULL,ProcessedAtUtc datetime2 NOT NULL,CONSTRAINT PK_ProcessedMessages PRIMARY KEY(MessageId,MessageType));
-- The RemoteStudio negative fixture explicitly exercises this extra DB defense.
-- Canonical 0007 has no source CHECK; do not claim this is migration-installed.
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.Audit_Logs') AND name=N'CK_Audit_Logs_Source')
 ALTER TABLE dbo.Audit_Logs WITH CHECK ADD CONSTRAINT CK_Audit_Logs_Source CHECK([Source]=N'Backend' OR [Source]=N'AgentStudioRemote');
