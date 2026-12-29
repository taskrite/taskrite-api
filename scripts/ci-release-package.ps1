$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'This package job requires the configured Windows PowerShell 7 shell runner.' }
if ([string]::IsNullOrWhiteSpace($env:TASKRITE_WEB_PATH)) { throw 'TASKRITE_WEB_PATH must identify the matching frontend checkout.' }
$frontend = (Resolve-Path -LiteralPath $env:TASKRITE_WEB_PATH).Path
Push-Location $frontend
try {
    & npm.cmd ci --legacy-peer-deps
    if ($LASTEXITCODE -ne 0) { throw 'Frontend dependency installation failed.' }
    & npm.cmd run release:test
    if ($LASTEXITCODE -ne 0) { throw 'Release configuration tests failed.' }
    & npx.cmd playwright install chromium
    if ($LASTEXITCODE -ne 0) { throw 'Chromium installation failed.' }
}
finally { Pop-Location }
$version = if ($env:CI_COMMIT_TAG) { $env:CI_COMMIT_TAG } else { $env:CI_COMMIT_SHORT_SHA }
& (Join-Path $PSScriptRoot 'package-release.ps1') -Version $version -WebPath $frontend
