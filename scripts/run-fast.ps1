param(
    [string]$Configuration = "Debug",
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root "TaskRite.Api.Runtime.sln"
$project = Join-Path $root "TaskRite.Api.csproj"

if (-not $NoBuild) {
    $buildArgs = @("build", $solution, "--no-restore", "--configuration", $Configuration, "--verbosity", "minimal")
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$runArgs = @("run", "--project", $project, "--configuration", $Configuration, "--no-restore")
if ($NoBuild) {
    $runArgs += "--no-build"
}

& dotnet @runArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
