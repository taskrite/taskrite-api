param(
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root "TaskRite.Api.Runtime.sln"
$buildArgs = @("build", $solution, "--no-restore", "--configuration", $Configuration, "--verbosity", "minimal")
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
