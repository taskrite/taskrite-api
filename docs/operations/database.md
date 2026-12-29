# TaskRite Database Operations

## Source of truth

TaskRite database schema changes are versioned under `database/migrations` and applied by `src/TaskRite.DatabaseMigrator`. New schema work must be added as a new `NNNN_description.sql` file. Do not edit a migration that has already been applied to any shared, CI, staging, production, or customer database.

PostgreSQL has its own files under `database/postgresql/migrations`, which start with the complete schema of today. A schema change needs a file in both folders. On PostgreSQL, tables and columns keep the names they have on SQL Server, and the functions at the top of the first file provide the SQL Server functions the shared queries use.

A new SQL Server migration also needs a line in both catalogs next to the migrator tests, see [`CONTRIBUTING.md`](../../CONTRIBUTING.md).

## Migration history

The migrator creates `dbo.SchemaMigrations` with `MigrationId`, `Checksum`, `AppliedAtUtc`, and `DurationMs`. Applied migrations are skipped when the stored checksum matches the file checksum. A checksum mismatch fails the run because applied migrations are immutable.

## Commands

For PostgreSQL, set `Database__Provider=PostgreSql` in the environment and pass a PostgreSQL connection string. `reconcile` examines older SQL Server installations and does not exist for PostgreSQL. There is no tool that moves data from one database to the other.

Check status:

```powershell
dotnet run --project src/TaskRite.DatabaseMigrator/TaskRite.DatabaseMigrator.csproj -- status --connection "<connection string>"
```

Apply migrations:

```powershell
dotnet run --project src/TaskRite.DatabaseMigrator/TaskRite.DatabaseMigrator.csproj -- migrate --connection "<connection string>"
```

Create the target database when missing, then apply migrations:

```powershell
dotnet run --project src/TaskRite.DatabaseMigrator/TaskRite.DatabaseMigrator.csproj -- migrate --connection "<connection string>" --create-database
```

## Optional scripts

`database/optional` holds scripts for features that are off by default. The migrator does not run them; each folder has a README. At the moment there is one: [refresh tokens with a server key](../../database/optional/refresh-token-hmac/README.md).

## Runtime policy

The API does not auto-migrate on startup. The only table it creates itself, on SQL Server, is `dbo.TaskDueDateReminderLog`, which records the due date reminders it sent. Deployment automation, CI, or an operator must run the migrator explicitly before starting the new API version. This keeps production startup predictable and makes failed migrations visible before traffic is sent to the application.

## Safety rules

The migrator refuses SQL Server system databases: `master`, `model`, `msdb`, and `tempdb`, and the PostgreSQL databases `postgres`, `template0`, and `template1`. On-prem and SaaS application database names are allowed.

Always take a backup before production or customer upgrades. For rollback, restore the backup and redeploy the previous application version; do not edit migration history rows by hand.

## Databases without migration history

The migrator stops with "Unrecorded schema effects" when a table or column of a pending migration already exists. Compare the database with `reconcile --dry-run` before you change anything; it only reads.

## Current baseline caveat

`0001_current_integration_schema_baseline.sql` was derived from the currently available integration bootstrap schema so CI and fresh test installs use a canonical migration path immediately. Because the historical production schema was not fully represented by a single existing artifact, environments with older or customer-specific databases should be validated with `status`, a backup, and a staging restore before production upgrade.
