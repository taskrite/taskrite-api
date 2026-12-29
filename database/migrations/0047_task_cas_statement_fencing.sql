-- Zero-row operations are no-ops. Multiple task statements require an already verified same-transaction CAS or initial creation proof.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
CREATE OR ALTER TRIGGER dbo.TR_Tasks_CAS_CreateV1 ON dbo.Tasks AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 IF NOT EXISTS(SELECT 1 FROM inserted) RETURN;
 IF (SELECT COUNT(*) FROM inserted)<>1 THROW 51045,'CAS creation requires one task per statement',1;
 DECLARE @id int=(SELECT Id FROM inserted),@tx bigint=CURRENT_TRANSACTION_ID();
 EXEC sys.sp_set_session_context @key=N'TaskCASCreatedIdV1',@value=@id;
 EXEC sys.sp_set_session_context @key=N'TaskCASCreatedTransactionV1',@value=@tx;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Tasks_CAS_WriteV1 ON dbo.Tasks AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 IF NOT EXISTS(SELECT 1 FROM deleted) RETURN;
 IF (SELECT COUNT(*) FROM deleted)<>1 THROW 51045,'CAS requires one task per statement',1;
 DECLARE @id int=(SELECT Id FROM deleted),@tx bigint=CURRENT_TRANSACTION_ID();
 IF @id=TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASCreatedIdV1')) AND @tx=TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASCreatedTransactionV1')) RETURN;
 IF TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASIdV1')) IS NULL OR TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASIdV1'))<>@id
  OR TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASTransactionV1')) IS NULL OR TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASTransactionV1'))<>@tx
  OR TRY_CONVERT(binary(8),SESSION_CONTEXT(N'TaskCASVersionV1')) IS NULL
  THROW 51045,'Task CAS context mismatch',1;
 IF TRY_CONVERT(binary(8),SESSION_CONTEXT(N'TaskCASVersionV1'))<>(SELECT ConcurrencyVersion FROM deleted)
  AND NOT (ISNULL(TRY_CONVERT(bigint,SESSION_CONTEXT(N'TaskCASWriteTransactionV1')),-1)=@tx AND ISNULL(TRY_CONVERT(int,SESSION_CONTEXT(N'TaskCASWriteIdV1')),-1)=@id)
  THROW 51045,'Task CAS revision mismatch',1;
 EXEC sys.sp_set_session_context @key=N'TaskCASWriteTransactionV1',@value=@tx;
 EXEC sys.sp_set_session_context @key=N'TaskCASWriteIdV1',@value=@id;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TaskSprintAssignments_CAS_V1 ON dbo.TaskSprintAssignments AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.TaskConcurrencyPolicyV1 WHERE Id=1 AND Enforced=1) RETURN;
 DECLARE @tx bigint=CURRENT_TRANSACTION_ID();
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
