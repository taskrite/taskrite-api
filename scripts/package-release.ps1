param(
    [string]$Version,
    [string]$WebPath = $env:TASKRITE_WEB_PATH,
    [string]$FrontendApiUrl = $env:REACT_APP_API_BASE_URL,
    [string]$FrontendDeploymentMode = $env:REACT_APP_DEPLOYMENT_MODE,
    [string]$OutputRoot = "artifacts\release",
    [switch]$SkipFrontendBuild,
    [switch]$NoArchive
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $repoRoot

if ([string]::IsNullOrWhiteSpace($Version)) {
    $timestamp = (Get-Date).ToUniversalTime().ToString("yyyyMMddTHHmmssZ")
    $Version = "local-$timestamp"
}

# Validate frontend configuration before publishing or touching any release output.
if ([string]::IsNullOrWhiteSpace($WebPath)) {
    throw "WebPath is required so the release package contains the TaskRite web artifact."
}
$webPathFull = Resolve-Path $WebPath
$savedApiUrl = $env:REACT_APP_API_BASE_URL
$savedMode = $env:REACT_APP_DEPLOYMENT_MODE
try {
    if ($PSBoundParameters.ContainsKey('FrontendApiUrl') -or -not [string]::IsNullOrWhiteSpace($FrontendApiUrl)) { $env:REACT_APP_API_BASE_URL = $FrontendApiUrl }
    if ($PSBoundParameters.ContainsKey('FrontendDeploymentMode') -or -not [string]::IsNullOrWhiteSpace($FrontendDeploymentMode)) { $env:REACT_APP_DEPLOYMENT_MODE = $FrontendDeploymentMode }
    Push-Location $webPathFull
    try {
        & node release/build.cjs --check
        if ($LASTEXITCODE -ne 0) { throw "Frontend release configuration is invalid." }
        if (-not $SkipFrontendBuild) {
            $npmCommand = if (Get-Command npm.cmd -ErrorAction SilentlyContinue) { 'npm.cmd' } else { 'npm' }
            & $npmCommand run build
            if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
        }
        # Reused artifacts must match expected URL/mode/hashes and boot too.
        & node release/artifact-smoke.cjs build
        if ($LASTEXITCODE -ne 0) { throw "Frontend artifact acceptance failed." }
    }
    finally { Pop-Location }
}
finally {
    $env:REACT_APP_API_BASE_URL = $savedApiUrl
    $env:REACT_APP_DEPLOYMENT_MODE = $savedMode
}

$migrations = Get-ChildItem -Path "database\migrations" -Filter "*.sql" | Sort-Object Name
if ($migrations.Count -eq 0) {
    throw "No database migrations found."
}
$expectedSchemaMigration = [IO.Path]::GetFileNameWithoutExtension($migrations[-1].Name)

$outputRootFull = Join-Path $repoRoot $OutputRoot
$releaseName = "TaskRite_$Version"
$releaseRoot = Join-Path $outputRootFull $releaseName
$archivePath = Join-Path $outputRootFull "$releaseName.zip"

if (Test-Path -LiteralPath $releaseRoot) {
    Remove-Item -LiteralPath $releaseRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
New-Item -ItemType Directory -Force -Path $outputRootFull | Out-Null

$apiPublish = Join-Path $releaseRoot "api"
$migratorPublish = Join-Path $releaseRoot "migrator"
$webPublish = Join-Path $releaseRoot "web"

& dotnet publish "TaskRite.Api.csproj" --configuration Release --output $apiPublish -p:UseAppHost=false
if ($LASTEXITCODE -ne 0) { throw "API publish failed." }
& dotnet publish "src\TaskRite.DatabaseMigrator\TaskRite.DatabaseMigrator.csproj" --configuration Release --output $migratorPublish -p:UseAppHost=false
if ($LASTEXITCODE -ne 0) { throw "Migrator publish failed." }

New-Item -ItemType Directory -Force -Path (Join-Path $releaseRoot "database") | Out-Null
Copy-Item -Path "LICENSE" -Destination $releaseRoot -Force
Copy-Item -Path "database\migrations" -Destination (Join-Path $releaseRoot "database") -Recurse -Force

New-Item -ItemType Directory -Force -Path (Join-Path $releaseRoot "config") | Out-Null
Copy-Item -Path "config\env.example" -Destination (Join-Path $releaseRoot "config\env.example") -Force
Copy-Item -Path "config\appsettings.example.json" -Destination (Join-Path $releaseRoot "config\appsettings.example.json") -Force

New-Item -ItemType Directory -Force -Path (Join-Path $releaseRoot "docs\operations") | Out-Null
Copy-Item -Path "docs\operations\*.md" -Destination (Join-Path $releaseRoot "docs\operations") -Force

New-Item -ItemType Directory -Force -Path (Join-Path $releaseRoot "scripts") | Out-Null
Copy-Item -Path "scripts\backup-database.ps1","scripts\restore-database.ps1","scripts\ci-wait-sql.sh" -Destination (Join-Path $releaseRoot "scripts") -Force

$webBuild = Join-Path $webPathFull "build"
if (-not (Test-Path -LiteralPath $webBuild)) {
    throw "Frontend build output was not found: $webBuild"
}
Copy-Item -Path $webBuild -Destination $webPublish -Recurse -Force

@"
TaskRiteVersion=$Version
ExpectedSchemaMigration=$expectedSchemaMigration
BuiltAtUtc=$((Get-Date).ToUniversalTime().ToString("o"))
"@ | Set-Content -Path (Join-Path $releaseRoot "VERSION") -Encoding UTF8

$sensitivePatterns = @(
    "(^|[\\/])\.env($|\.)",
    "appsettings\.Production\.json$",
    "\.pfx$",
    "\.pem$",
    "\.p12$",
    "\.bak$",
    "\.backup$",
    "id_rsa$",
    "id_ed25519$",
    "credentials\.json$",
    "secrets\.json$",
    "(^|[\\/])uploads([\\/]|$)",
    "(^|[\\/])wwwroot[\\/]uploads([\\/]|$)",
    "(^|[\\/])logs?([\\/]|$)"
)
$forbiddenFiles = Get-ChildItem -Path $releaseRoot -File -Recurse | Where-Object {
    $relative = $_.FullName.Substring($releaseRoot.Length).TrimStart('\', '/')
    foreach ($pattern in $sensitivePatterns) {
        if ($relative -match $pattern) { return $true }
    }
    return $false
}
if ($forbiddenFiles) {
    $names = ($forbiddenFiles | Select-Object -ExpandProperty FullName) -join [Environment]::NewLine
    throw "Release package contains forbidden sensitive file names:$([Environment]::NewLine)$names"
}

$manifest = Join-Path $releaseRoot "checksums.sha256"
Get-ChildItem -Path $releaseRoot -File -Recurse |
    Where-Object { $_.FullName -ne $manifest } |
    Sort-Object FullName |
    ForEach-Object {
        $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName
        $relative = $_.FullName.Substring($releaseRoot.Length).TrimStart('\', '/') -replace '\\', '/'
        "$($hash.Hash.ToLowerInvariant())  $relative"
    } | Set-Content -Path $manifest -Encoding ASCII

if (-not $NoArchive) {
    if (Test-Path -LiteralPath $archivePath) {
        Remove-Item -LiteralPath $archivePath -Force
    }
    Compress-Archive -Path (Join-Path $releaseRoot "*") -DestinationPath $archivePath -Force
    $archiveHash = Get-FileHash -Algorithm SHA256 -LiteralPath $archivePath
    "$($archiveHash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($archivePath))" | Set-Content -Path (Join-Path $outputRootFull "$releaseName.zip.sha256") -Encoding ASCII
}

Write-Host "Release package: $releaseRoot"
if (-not $NoArchive) {
    Write-Host "Release archive: $archivePath"
}
