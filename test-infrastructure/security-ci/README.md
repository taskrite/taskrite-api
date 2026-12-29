# SQL Server tests in Docker

`run.py` runs the integration and migrator tests against a new SQL Server container. The containers have no access to the network, to your configuration files or to other databases, and are removed at the end. A run never touches containers it did not start.

## You need

- the .NET SDK in `global.json`
- Python 3.11 or newer with the `cryptography` package
- Docker on the same machine, with Linux containers and about 8 GB of free memory
- these images, which `run.py` does not download itself:

  ```bash
  docker pull python:3.12-alpine
  docker pull mcr.microsoft.com/dotnet/aspnet:10.0
  docker pull mcr.microsoft.com/mssql/server:2025-latest
  docker pull rabbitmq:3.13.7-alpine
  ```

## Run

Build the test projects first. On Linux:

```bash
bash test-infrastructure/security-ci/build.sh
```

On Windows:

```powershell
foreach ($name in "TaskRite.Api.IntegrationTests", "TaskRite.DatabaseMigrator.Tests", "SecurityCiRunner") {
  dotnet build "Tests/$name/$name.csproj" -c Release -p:UseAppHost=false "-p:BackendRoot=$PWD"
}
```

Then, one command at a time:

```bash
python3 test-infrastructure/security-ci/run.py --migrator-only
python3 test-infrastructure/security-ci/run-group.py 1 3
python3 test-infrastructure/security-ci/run-group.py 2 3
python3 test-infrastructure/security-ci/run-group.py 3 3
```

`run-group.py <number> <count>` runs one part of the integration tests, because a container may work for at most 30 minutes. To run single classes:

```bash
python3 test-infrastructure/security-ci/run.py --integration-only --integration-class TaskRite.Api.IntegrationTests.FreshInstallTests
```

By default the tests use a database with the older schema that existed before the migrations. Add `--canonical` to use a database built only by the migrations. Both have to pass.

The results are in `artifacts/security-ci/evidence`. The exit code is 0 only when every test passed and everything was cleaned up.
