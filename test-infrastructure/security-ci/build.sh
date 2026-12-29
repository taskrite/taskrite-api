#!/usr/bin/env bash
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"
expected="$(python3 -c 'import json;print(json.load(open("global.json"))["sdk"]["version"])')"
test "$(dotnet --version)" = "$expected"
python3 -c 'import cryptography; import sys; assert sys.version_info >= (3,11)'
# Dependencies are the repository's existing pinned .NET packages. The host runner
# must provision Python/cryptography and Docker images; this script installs no tools.
for name in TaskRite.Api.IntegrationTests TaskRite.DatabaseMigrator.Tests SecurityCiRunner; do
  dotnet restore "Tests/$name/$name.csproj"
  dotnet build "Tests/$name/$name.csproj" --no-restore -c Release -p:UseAppHost=false -p:BackendRoot="$root"
done
