param(
    [Parameter(Mandatory = $true)]
    [string[]]$SqlcmdArgs,

    [Parameter(Mandatory = $true)]
    [string]$TargetDatabaseName,

    [Parameter(Mandatory = $true)]
    [string]$BackupPath,

    [switch]$Force
)

$ErrorActionPreference = "Stop"
$forbidden = @("master", "model", "msdb", "tempdb")
if ($forbidden -contains $TargetDatabaseName.Trim().ToLowerInvariant()) {
    throw "Refusing to restore over SQL Server system database '$TargetDatabaseName'."
}

if (-not $Force) {
    throw "Restore is destructive. Re-run with -Force after confirming target database and backup path."
}

if (-not (Test-Path -LiteralPath $BackupPath)) {
    throw "Backup file was not found: $BackupPath"
}

if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw "sqlcmd was not found. Install Microsoft sqlcmd tooling or run the documented SQL manually."
}

$escapedBackupPath = $BackupPath.Replace("'", "''")
$escapedTargetDatabaseName = $TargetDatabaseName.Replace("'", "''")

$verifyQuery = "RESTORE VERIFYONLY FROM DISK = N'$escapedBackupPath' WITH CHECKSUM;"
& sqlcmd @SqlcmdArgs -C -b -d master -Q $verifyQuery
if ($LASTEXITCODE -ne 0) {
    throw "RESTORE VERIFYONLY failed for backup: $BackupPath"
}

$multiUserQuery = @"
IF CONVERT(NVARCHAR(60), DATABASEPROPERTYEX(N'$escapedTargetDatabaseName', 'Status')) = N'ONLINE'
BEGIN
    DECLARE @MultiUserSql NVARCHAR(MAX) = N'ALTER DATABASE ' + QUOTENAME(N'$escapedTargetDatabaseName') + N' SET MULTI_USER WITH ROLLBACK IMMEDIATE;';
    EXEC sys.sp_executesql @MultiUserSql;
END;
"@

$restoreQuery = @"
DECLARE @BackupPath NVARCHAR(4000) = N'$escapedBackupPath';
DECLARE @TargetDatabaseName SYSNAME = N'$escapedTargetDatabaseName';
DECLARE @DataPath NVARCHAR(4000) = CONVERT(NVARCHAR(4000), SERVERPROPERTY('InstanceDefaultDataPath'));
DECLARE @LogPath NVARCHAR(4000) = CONVERT(NVARCHAR(4000), SERVERPROPERTY('InstanceDefaultLogPath'));

IF @DataPath IS NULL OR LEN(@DataPath) = 0
BEGIN
    THROW 51000, 'SQL Server did not report InstanceDefaultDataPath. Configure the instance default data path before restore.', 1;
END;

IF @LogPath IS NULL OR LEN(@LogPath) = 0
BEGIN
    SET @LogPath = @DataPath;
END;

IF RIGHT(@DataPath, 1) NOT IN ('\', '/')
BEGIN
    SET @DataPath = @DataPath + '\';
END;

IF RIGHT(@LogPath, 1) NOT IN ('\', '/')
BEGIN
    SET @LogPath = @LogPath + '\';
END;

DECLARE @FileList TABLE
(
    LogicalName NVARCHAR(128),
    PhysicalName NVARCHAR(260),
    [Type] CHAR(1),
    FileGroupName NVARCHAR(128) NULL,
    Size NUMERIC(20,0),
    MaxSize NUMERIC(20,0),
    FileId BIGINT,
    CreateLSN NUMERIC(25,0),
    DropLSN NUMERIC(25,0) NULL,
    UniqueId UNIQUEIDENTIFIER,
    ReadOnlyLSN NUMERIC(25,0) NULL,
    ReadWriteLSN NUMERIC(25,0) NULL,
    BackupSizeInBytes BIGINT,
    SourceBlockSize INT,
    FileGroupId INT,
    LogGroupGUID UNIQUEIDENTIFIER NULL,
    DifferentialBaseLSN NUMERIC(25,0) NULL,
    DifferentialBaseGUID UNIQUEIDENTIFIER NULL,
    IsReadOnly BIT,
    IsPresent BIT,
    TDEThumbprint VARBINARY(32) NULL,
    SnapshotUrl NVARCHAR(360) NULL
);

DECLARE @FileListSql NVARCHAR(MAX) = N'RESTORE FILELISTONLY FROM DISK = N''' + REPLACE(@BackupPath, '''', '''''') + N'''';
INSERT INTO @FileList
EXEC sys.sp_executesql @FileListSql;

IF NOT EXISTS (SELECT 1 FROM @FileList WHERE [Type] = 'D') OR NOT EXISTS (SELECT 1 FROM @FileList WHERE [Type] = 'L')
BEGIN
    THROW 51001, 'Backup does not contain at least one data file and one log file.', 1;
END;

DECLARE @FirstLogFileId BIGINT = (SELECT MIN(FileId) FROM @FileList WHERE [Type] = 'L');
DECLARE @TargetFiles TABLE (LogicalName NVARCHAR(128), TargetPath NVARCHAR(4000));

/* The primary data file always has id 1. Types other than D and L are FILESTREAM and full-text folders. */
INSERT INTO @TargetFiles (LogicalName, TargetPath)
SELECT LogicalName,
    CASE
        WHEN [Type] = 'D' AND FileId = 1 THEN @DataPath + @TargetDatabaseName + N'.mdf'
        WHEN [Type] = 'D' THEN @DataPath + @TargetDatabaseName + N'_' + CONVERT(NVARCHAR(20), FileId) + N'.ndf'
        WHEN [Type] = 'L' AND FileId = @FirstLogFileId THEN @LogPath + @TargetDatabaseName + N'_log.ldf'
        WHEN [Type] = 'L' THEN @LogPath + @TargetDatabaseName + N'_log_' + CONVERT(NVARCHAR(20), FileId) + N'.ldf'
        ELSE @DataPath + @TargetDatabaseName + N'_' + CONVERT(NVARCHAR(20), FileId)
    END
FROM @FileList;

DECLARE @Moves NVARCHAR(MAX) = N'';
SELECT @Moves = @Moves + N' MOVE N''' + REPLACE(LogicalName, '''', '''''') + N''' TO N''' + REPLACE(TargetPath, '''', '''''') + N''','
FROM @TargetFiles;

/* The database is not dropped: a restore that cannot start must leave it as it was. */
IF CONVERT(NVARCHAR(60), DATABASEPROPERTYEX(@TargetDatabaseName, 'Status')) = N'ONLINE'
BEGIN
    DECLARE @SingleUserSql NVARCHAR(MAX) = N'ALTER DATABASE ' + QUOTENAME(@TargetDatabaseName) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE;';
    EXEC sys.sp_executesql @SingleUserSql;
END;

DECLARE @RestoreSql NVARCHAR(MAX) = CONVERT(NVARCHAR(MAX), N'RESTORE DATABASE ') + QUOTENAME(@TargetDatabaseName) +
    N' FROM DISK = N''' + REPLACE(@BackupPath, '''', '''''') + N'''' +
    N' WITH' + @Moves + N' RECOVERY, REPLACE, CHECKSUM, STATS = 10;';

/* A failed RESTORE does not end the batch, so the database is opened again before the failure is reported. */
DECLARE @RestoreError INT;
EXEC sys.sp_executesql @RestoreSql;
SET @RestoreError = @@ERROR;

$multiUserQuery

IF @RestoreError <> 0
BEGIN
    THROW 51002, 'RESTORE DATABASE failed. The error is shown above.', 1;
END;

SELECT LogicalName, TargetPath FROM @TargetFiles;
"@

& sqlcmd @SqlcmdArgs -C -b -W -d master -Q $restoreQuery
if ($LASTEXITCODE -ne 0) {
    # The batch above already did this unless its session was lost.
    & sqlcmd @SqlcmdArgs -C -b -d master -Q $multiUserQuery
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Could not return '$TargetDatabaseName' to MULTI_USER. Check its state before use."
    }
    throw "Restore failed for target database: $TargetDatabaseName"
}

Write-Host "Backup verified and restored to target database: $TargetDatabaseName"
