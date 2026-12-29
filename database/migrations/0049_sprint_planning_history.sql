-- Additive: never backfill historical analytics from today's task values.
SET XACT_ABORT ON;
GO
IF COL_LENGTH('dbo.TaskSprints','SprintRevision') IS NULL
 ALTER TABLE dbo.TaskSprints ADD SprintRevision bigint NOT NULL CONSTRAINT DF_TaskSprints_SprintRevision DEFAULT(0);
GO
-- Explicit backlog placement is distinct from preserved historical memberships.
IF COL_LENGTH('dbo.Tasks','BacklogSourceSprintId') IS NULL
 ALTER TABLE dbo.Tasks ADD BacklogSourceSprintId int NULL REFERENCES dbo.TaskSprints(Id);
GO
IF OBJECT_ID('dbo.SprintClosures','U') IS NULL
BEGIN
 CREATE TABLE dbo.SprintClosures(
  SprintId int NOT NULL CONSTRAINT PK_SprintClosures PRIMARY KEY REFERENCES dbo.TaskSprints(Id),
  ProductId int NOT NULL, Name nvarchar(200) NOT NULL, StartDate date NULL, EndDate date NULL,
  CompletedAtUtc datetime2(7) NOT NULL, CompletedBy int NOT NULL,
  PlannedStoryPoints bigint NOT NULL, CompletedStoryPoints bigint NOT NULL, IncompleteStoryPoints bigint NOT NULL,
  TotalTasks int NOT NULL, CompletedTasks int NOT NULL, IncompleteTasks int NOT NULL,
  UnfinishedDisposition varchar(10) NOT NULL, TargetSprintId int NULL,
  SendReportEmail bit NOT NULL,
  CONSTRAINT CK_SprintClosures_Disposition CHECK(UnfinishedDisposition IN('keep','backlog','sprint'))
 );
 CREATE INDEX IX_SprintClosures_Product ON dbo.SprintClosures(ProductId,CompletedAtUtc DESC);
 CREATE TABLE dbo.SprintClosureTasks(
  SprintId int NOT NULL REFERENCES dbo.SprintClosures(SprintId), TaskId int NOT NULL,
  Title nvarchar(max) NOT NULL, StoryPoints int NULL, IsCompleted bit NOT NULL,
  SprintRevision bigint NOT NULL, MembershipIdsJson nvarchar(max) NOT NULL,
  CONSTRAINT PK_SprintClosureTasks PRIMARY KEY(SprintId,TaskId)
 );
 CREATE TABLE dbo.SprintCompletionRequests(
  ProductId int NOT NULL, RequestKey varchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
  SprintId int NOT NULL REFERENCES dbo.SprintClosures(SprintId), UserId int NOT NULL,
  RequestHash varchar(64) NOT NULL, CreatedAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
  CONSTRAINT PK_SprintCompletionRequests PRIMARY KEY(ProductId,RequestKey)
 );
 CREATE TABLE dbo.SprintCommitments(
  SprintId int NOT NULL CONSTRAINT PK_SprintCommitments PRIMARY KEY REFERENCES dbo.TaskSprints(Id),
  ProductId int NOT NULL, CapturedAtUtc datetime2(7) NOT NULL, CalendarDate date NOT NULL,
  StartDate date NULL, EndDate date NULL, StoryPoints bigint NOT NULL, TaskCount int NOT NULL
 );
 CREATE TABLE dbo.SprintScheduleAudit(
  Id bigint IDENTITY PRIMARY KEY, SprintId int NOT NULL REFERENCES dbo.TaskSprints(Id),
  ProductId int NOT NULL, UserId int NOT NULL, ChangedAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
  OldStartDate date NULL, OldEndDate date NULL, NewStartDate date NOT NULL, NewEndDate date NOT NULL,
  OldRevision bigint NOT NULL, NewRevision bigint NOT NULL
 );
 CREATE INDEX IX_SprintScheduleAudit_Sprint ON dbo.SprintScheduleAudit(SprintId,ChangedAtUtc);
 CREATE TABLE dbo.SprintScopeEvents(
  Id bigint IDENTITY PRIMARY KEY, SprintId int NOT NULL REFERENCES dbo.TaskSprints(Id),
  ProductId int NOT NULL, TaskId int NOT NULL, OccurredAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
  CalendarDate AS CONVERT(date,OccurredAtUtc AT TIME ZONE 'UTC' AT TIME ZONE 'Turkey Standard Time'),
  Kind varchar(20) NOT NULL, OldPoints int NULL, NewPoints int NULL, WasDone bit NULL, IsDone bit NULL
 );
 CREATE INDEX IX_SprintScopeEvents_SprintTime ON dbo.SprintScopeEvents(SprintId,OccurredAtUtc) INCLUDE(Kind,OldPoints,NewPoints);
 CREATE TABLE dbo.SprintDailySnapshots(
  SprintId int NOT NULL REFERENCES dbo.TaskSprints(Id), ProductId int NOT NULL, SnapshotDate date NOT NULL,
  ObservedAtUtc datetime2(7) NOT NULL, RemainingStoryPoints bigint NOT NULL, CompletedStoryPoints bigint NOT NULL,
  AddedStoryPoints bigint NOT NULL, RemovedStoryPoints bigint NOT NULL, AddedTasks int NOT NULL, RemovedTasks int NOT NULL,
  CONSTRAINT PK_SprintDailySnapshots PRIMARY KEY(SprintId,SnapshotDate)
 );
 CREATE TABLE dbo.SprintEventOutbox(
  Id uniqueidentifier NOT NULL CONSTRAINT PK_SprintEventOutbox PRIMARY KEY,
  SprintId int NOT NULL REFERENCES dbo.TaskSprints(Id), ProductId int NOT NULL,
  EventName varchar(40) NOT NULL, CreatedAtUtc datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME(),
  LeaseUntilUtc datetime2(7) NULL, DeliveredAtUtc datetime2(7) NULL
 );
 CREATE INDEX IX_SprintEventOutbox_Pending ON dbo.SprintEventOutbox(DeliveredAtUtc,LeaseUntilUtc,CreatedAtUtc);
END;
GO
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.TaskSprintAssignments') AND name='IX_TaskSprintAssignments_SprintPlanning')
 CREATE INDEX IX_TaskSprintAssignments_SprintPlanning ON dbo.TaskSprintAssignments(SprintId,IsDeleted,TaskId);
GO
CREATE OR ALTER TRIGGER dbo.TR_SprintClosures_Immutable ON dbo.SprintClosures AFTER UPDATE,DELETE AS
BEGIN
 IF EXISTS(SELECT 1 FROM deleted) THROW 51049,'Sprint closure history is immutable',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_SprintClosureTasks_Immutable ON dbo.SprintClosureTasks AFTER UPDATE,DELETE AS
BEGIN
 IF EXISTS(SELECT 1 FROM deleted) THROW 51049,'Sprint closure scope is immutable',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_SprintCommitments_Immutable ON dbo.SprintCommitments AFTER UPDATE,DELETE AS
BEGIN
 IF EXISTS(SELECT 1 FROM deleted) THROW 51049,'Sprint commitment is immutable',1;
END;
GO
-- Capture intraday value changes in the same transaction as every task writer.
-- This trigger deliberately does not replace or modify the existing CAS guards.
CREATE OR ALTER TRIGGER dbo.TR_Tasks_SprintAnalytics ON dbo.Tasks AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 INSERT dbo.SprintScopeEvents(SprintId,ProductId,TaskId,Kind,OldPoints,NewPoints,WasDone,IsDone)
 SELECT DISTINCT a.SprintId,d.ProductId,d.Id,
  CASE WHEN i.Id IS NULL OR i.IsDeleted=1 THEN 'remove' ELSE 'change' END,
  d.StoryPoints,CASE WHEN i.Id IS NULL OR i.IsDeleted=1 THEN NULL ELSE i.StoryPoints END,
  CASE WHEN oldColumn.Status='done' THEN 1 ELSE 0 END,
  CASE WHEN newColumn.Status='done' THEN 1 ELSE 0 END
 FROM deleted d LEFT JOIN inserted i ON i.Id=d.Id
 JOIN dbo.TaskSprintAssignments a ON a.TaskId=d.Id AND a.IsDeleted=0
 JOIN dbo.TaskSprints s ON s.Id=a.SprintId AND s.ProductId=d.ProductId AND s.Status='active' AND s.IsDeleted=0
 LEFT JOIN dbo.ProductColumns oldColumn ON oldColumn.Id=d.ProductColumnId AND oldColumn.ProductId=d.ProductId
 LEFT JOIN dbo.ProductColumns newColumn ON newColumn.Id=i.ProductColumnId AND newColumn.ProductId=i.ProductId
 WHERE d.IsDeleted=0 AND (i.Id IS NULL OR i.IsDeleted=1 OR ISNULL(d.StoryPoints,-1)<>ISNULL(i.StoryPoints,-1) OR ISNULL(d.ProductColumnId,-1)<>ISNULL(i.ProductColumnId,-1));
 UPDATE s SET SprintRevision=SprintRevision+1
 FROM dbo.TaskSprints s WHERE s.IsDeleted=0 AND s.Status IN('planned','active') AND EXISTS(
  SELECT 1 FROM dbo.TaskSprintAssignments a JOIN deleted d ON d.Id=a.TaskId
  LEFT JOIN inserted i ON i.Id=d.Id
  WHERE a.SprintId=s.Id AND a.IsDeleted=0 AND (i.Id IS NULL OR i.IsDeleted<>d.IsDeleted OR ISNULL(i.StoryPoints,-1)<>ISNULL(d.StoryPoints,-1) OR ISNULL(i.ProductColumnId,-1)<>ISNULL(d.ProductColumnId,-1)));
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TaskSprintAssignments_SprintAnalytics ON dbo.TaskSprintAssignments AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.Tasks t ON t.Id=i.TaskId
  LEFT JOIN dbo.TaskSprints s ON s.Id=i.SprintId
  WHERE i.IsDeleted=0 AND (s.Id IS NULL OR s.IsDeleted=1 OR s.ProductId<>t.ProductId OR
   (s.Status NOT IN('active','planned') AND NOT EXISTS(SELECT 1 FROM deleted d WHERE d.TaskId=i.TaskId AND d.SprintId=i.SprintId AND d.IsDeleted=0))))
  THROW 51049,'Sprint is not available for new membership',1;
 -- All admitted membership writers already CAS the parent task before inserting.
 -- Clear explicit backlog placement when work is planned again; retain the source history.
 UPDATE t SET BacklogSourceSprintId=NULL FROM dbo.Tasks t WHERE t.BacklogSourceSprintId IS NOT NULL AND EXISTS(
  SELECT 1 FROM inserted i JOIN dbo.TaskSprints s ON s.Id=i.SprintId AND s.ProductId=t.ProductId
  WHERE i.TaskId=t.Id AND i.IsDeleted=0 AND s.IsDeleted=0 AND s.Status IN('active','planned') AND LOWER(LTRIM(RTRIM(s.Name)))<>'backlog');
 -- Compare effective membership, not individual rows: the legacy writer replaces all rows.
 ;WITH changed AS(SELECT TaskId,SprintId FROM inserted UNION SELECT TaskId,SprintId FROM deleted),
 counts AS(SELECT c.TaskId,c.SprintId,
  (SELECT COUNT(*) FROM inserted i WHERE i.TaskId=c.TaskId AND i.SprintId=c.SprintId AND i.IsDeleted=0) NewActive,
  (SELECT COUNT(*) FROM deleted d WHERE d.TaskId=c.TaskId AND d.SprintId=c.SprintId AND d.IsDeleted=0) OldActive,
  (SELECT COUNT(*) FROM dbo.TaskSprintAssignments a WHERE a.TaskId=c.TaskId AND a.SprintId=c.SprintId AND a.IsDeleted=0) CurrentActive FROM changed c)
 INSERT dbo.SprintScopeEvents(SprintId,ProductId,TaskId,Kind,OldPoints,NewPoints,WasDone,IsDone)
 SELECT c.SprintId,t.ProductId,c.TaskId,CASE WHEN CurrentActive>0 THEN 'add' ELSE 'remove' END,
  CASE WHEN CurrentActive=0 THEN t.StoryPoints END,CASE WHEN CurrentActive>0 THEN t.StoryPoints END,
  CASE WHEN pc.Status='done' THEN 1 ELSE 0 END,CASE WHEN pc.Status='done' THEN 1 ELSE 0 END
 FROM counts c JOIN dbo.Tasks t ON t.Id=c.TaskId AND t.IsDeleted=0
 JOIN dbo.TaskSprints s ON s.Id=c.SprintId AND s.ProductId=t.ProductId AND s.Status='active' AND s.IsDeleted=0
 LEFT JOIN dbo.ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
 WHERE (CurrentActive=0 AND CurrentActive-NewActive+OldActive>0) OR (CurrentActive>0 AND CurrentActive-NewActive+OldActive=0);
 UPDATE s SET SprintRevision=SprintRevision+1 FROM dbo.TaskSprints s
 WHERE s.IsDeleted=0 AND s.Status IN('planned','active') AND EXISTS(
  SELECT 1 FROM (SELECT SprintId FROM inserted UNION SELECT SprintId FROM deleted) c WHERE c.SprintId=s.Id);
END;
GO
-- Workflow column changes also change completion semantics without writing Tasks.
CREATE OR ALTER TRIGGER dbo.TR_ProductColumns_SprintAnalytics ON dbo.ProductColumns AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 INSERT dbo.SprintScopeEvents(SprintId,ProductId,TaskId,Kind,OldPoints,NewPoints,WasDone,IsDone)
 SELECT DISTINCT s.Id,t.ProductId,t.Id,'workflow',t.StoryPoints,t.StoryPoints,
  CASE WHEN d.Status='done' THEN 1 ELSE 0 END,CASE WHEN i.Status='done' THEN 1 ELSE 0 END
 FROM inserted i JOIN deleted d ON d.Id=i.Id
 JOIN dbo.Tasks t ON t.ProductColumnId=i.Id AND t.ProductId=i.ProductId AND t.IsDeleted=0
 JOIN dbo.TaskSprintAssignments a ON a.TaskId=t.Id AND a.IsDeleted=0
 JOIN dbo.TaskSprints s ON s.Id=a.SprintId AND s.ProductId=t.ProductId AND s.Status='active' AND s.IsDeleted=0
 WHERE ISNULL(i.Status,'')<>ISNULL(d.Status,'');
 UPDATE s SET SprintRevision=SprintRevision+1 FROM dbo.TaskSprints s WHERE s.IsDeleted=0 AND s.Status IN('active','planned') AND EXISTS(
  SELECT 1 FROM dbo.TaskSprintAssignments a JOIN dbo.Tasks t ON t.Id=a.TaskId AND t.IsDeleted=0
  JOIN inserted i ON i.Id=t.ProductColumnId JOIN deleted d ON d.Id=i.Id
  WHERE a.SprintId=s.Id AND a.IsDeleted=0 AND ISNULL(i.Status,'')<>ISNULL(d.Status,''));
END;
GO
