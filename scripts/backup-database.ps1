param(
    [Parameter(Mandatory = $true)]
    [string[]]$SqlcmdArgs,

    [Parameter(Mandatory = $true)]
    [string]$DatabaseName,

    [Parameter(Mandatory = $true)]
    [string]$BackupDirectory,

    [string]$Version = "manual",
    [switch]$SkipVerify
)

$ErrorActionPreference = "Stop"
$forbidden = @("master", "model", "msdb", "tempdb")
if ($forbidden -contains $DatabaseName.Trim().ToLowerInvariant()) {
    throw "Refusing to back up SQL Server system database '$DatabaseName'."
}

if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw "sqlcmd was not found. Install Microsoft sqlcmd tooling or run the documented SQL manually."
}

New-Item -ItemType Directory -Force -Path $BackupDirectory | Out-Null
$timestamp = (Get-Date).ToUniversalTime().ToString("yyyyMMddTHHmmssZ")
$safeDatabase = $DatabaseName -replace '[^A-Za-z0-9_.-]', '_'
$safeVersion = $Version -replace '[^A-Za-z0-9_.-]', '_'
$backupPath = Join-Path $BackupDirectory "TaskRite_${safeDatabase}_${safeVersion}_${timestamp}.bak"

$escapedDatabaseName = $DatabaseName.Replace("]", "]]")
$escapedBackupPath = $backupPath.Replace("'", "''")
$query = @"
BACKUP DATABASE [$escapedDatabaseName]
TO DISK = N'$escapedBackupPath'
WITH COPY_ONLY, INIT, CHECKSUM, COMPRESSION, STATS = 10;
"@

& sqlcmd @SqlcmdArgs -C -b -d master -Q $query
if ($LASTEXITCODE -ne 0) {
    throw "BACKUP DATABASE failed; no verified backup was produced."
}

if (-not (Test-Path -LiteralPath $backupPath)) {
    throw "Backup command completed but expected backup file was not found: $backupPath"
}

if (-not $SkipVerify) {
    $verifyQuery = "RESTORE VERIFYONLY FROM DISK = N'$escapedBackupPath' WITH CHECKSUM;"
    & sqlcmd @SqlcmdArgs -C -b -d master -Q $verifyQuery
    if ($LASTEXITCODE -ne 0) {
        throw "RESTORE VERIFYONLY failed; backup must not be treated as verified."
    }
}

if ($SkipVerify) {
    Write-Host "Backup created without verification: $backupPath"
}
else {
    Write-Host "Backup ready: $backupPath"
}
