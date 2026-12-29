# Contributing

## Before you start

The [README](README.md) explains how to run the API. [`docs/backend-layers.md`](docs/backend-layers.md) explains the projects and where new code goes. For a large change, open an issue first.

## Making a change

1. Build and test:

   ```powershell
   dotnet build TaskRite.Api.sln
   dotnet test Tests/TaskRite.Api.Tests/TaskRite.Api.Tests.csproj
   ```

2. Add tests for behaviour you change. A new or changed query needs a test in `Tests/TaskRite.Api.DatabaseTests`, which runs on SQL Server and PostgreSQL, see [its README](Tests/TaskRite.Api.DatabaseTests/README.md). Tests of the whole API go to `Tests/TaskRite.Api.IntegrationTests` and run in Docker, see [`test-infrastructure/security-ci/README.md`](test-infrastructure/security-ci/README.md).
3. Format the files you changed: `dotnet format whitespace TaskRite.Api.sln --include <files>`.
4. Keep secrets, customer data and private addresses out of code, tests and logs. Log the type of an exception with `FailureCode.Of(error)`, not its message.

## Database changes

Put a schema change in a new file in `database/migrations`, named `NNNN_description.sql` with the next free number. Never edit an existing migration: its checksum is recorded in every database. Put the same change for PostgreSQL in a new file in `database/postgresql/migrations`, which has its own numbers and no catalogs.

- The migrator runs each file in a transaction, so do not write `BEGIN TRAN` or `COMMIT`.
- Separate a new column and the statements that use it with `GO`.
- Save the file as UTF-8 without a byte order mark and with LF line endings.
- Add the file to both catalogs in `Tests/TaskRite.DatabaseMigrator.Tests`. `<sha256>` is the lowercase SHA-256 of the file:

  | File | Line |
  | --- | --- |
  | `migration-catalog.sha256` | `NNNN_description:<sha256>` |
  | `migration-execution-catalog.sha256` | `NNNN_description:<sha256>:<sha256>:1` |

## License

Contributions are published under the license of the project, `AGPL-3.0-only`.
