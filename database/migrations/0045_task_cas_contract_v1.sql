-- Additive CAS contract. Activation requires a separate reviewed policy+application flag step.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF COL_LENGTH(N'dbo.Tasks',N'ConcurrencyVersion') IS NOT NULL
 THROW 51045,'Existing CAS schema requires explicit compatibility review',1;
ALTER TABLE dbo.Tasks ADD ConcurrencyVersion rowversion NOT NULL;
CREATE TABLE dbo.TaskConcurrencyPolicyV1(Id int NOT NULL CONSTRAINT PK_TaskConcurrencyPolicyV1 PRIMARY KEY,Enforced bit NOT NULL,ContractVersion int NOT NULL,CONSTRAINT CK_TaskConcurrencyPolicyV1_Id CHECK(Id=1),CONSTRAINT CK_TaskConcurrencyPolicyV1_Version CHECK(ContractVersion=1));
INSERT dbo.TaskConcurrencyPolicyV1 VALUES(1,0,1);
GO
CREATE OR ALTER TRIGGER dbo.TR_Tasks_CAS_CreateV1 ON dbo.Tasks AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 IF (SELECT COUNT(*) FROM inserted)<>1 THROW 51045,'CAS creation requires one task per statement',1;
 DECLARE @id int=(SELECT Id FROM inserted),@tx bigint=(SELECT transaction_id FROM sys.dm_tran_current_transaction);
 EXEC sys.sp_set_session_context @key=N'TaskCASCreatedIdV1',@value=@id;
 EXEC sys.sp_set_session_context @key=N'TaskCASCreatedTransactionV1',@value=@tx;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Tasks_CAS_WriteV1 ON dbo.Tasks AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 IF (SELECT COUNT(*) FROM deleted)<>1 THROW 51045,'CAS requires one task per statement',1;
 DECLARE @id int=(SELECT Id FROM deleted),@tx bigint=(SELECT transaction_id FROM sys.dm_tran_current_transaction);
 IF TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASIdV1')) IS NULL OR TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASIdV1'))<>@id
  OR TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASTransactionV1')) IS NULL OR TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASTransactionV1'))<>@tx
  OR TRY_CONVERT(binary(8),SESSION_CONTEXT(N'TaskCASVersionV1')) IS NULL
  OR TRY_CONVERT(binary(8),SESSION_CONTEXT(N'TaskCASVersionV1'))<>(SELECT ConcurrencyVersion FROM deleted)
  THROW 51045,'Task CAS context or revision mismatch',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TaskSprintAssignments_CAS_V1 ON dbo.TaskSprintAssignments AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 DECLARE @tx bigint=(SELECT transaction_id FROM sys.dm_tran_current_transaction);
 IF EXISTS(
  SELECT TaskId FROM inserted UNION SELECT TaskId FROM deleted
  EXCEPT
  SELECT Id FROM dbo.Tasks WHERE
   (Id=TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASCreatedIdV1')) AND @tx=TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASCreatedTransactionV1')))
   OR (Id=TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASIdV1')) AND @tx=TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASTransactionV1'))
    AND ConcurrencyVersion<>TRY_CONVERT(binary(8),SESSION_CONTEXT(N'TaskCASVersionV1')))
 ) THROW 51045,'Sprint membership requires parent task CAS in the same transaction',1;
END;
GO
