SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Tasks', 'AssignedToUserId') IS NULL
BEGIN
    ALTER TABLE dbo.Tasks ADD AssignedToUserId INT NULL;
END;

IF COL_LENGTH('dbo.TaskSprintAssignments', 'DeletedAt') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSprintAssignments ADD DeletedAt DATETIME2(0) NULL;
END;

IF COL_LENGTH('dbo.TaskSprintAssignments', 'DeletedBy') IS NULL
BEGIN
    ALTER TABLE dbo.TaskSprintAssignments ADD DeletedBy INT NULL;
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Tasks_AssignedToUserId' AND object_id = OBJECT_ID('dbo.Tasks'))
BEGIN
    EXEC(N'CREATE INDEX IX_Tasks_AssignedToUserId
        ON dbo.Tasks(AssignedToUserId)
        WHERE AssignedToUserId IS NOT NULL;');
END;

COMMIT TRANSACTION;
