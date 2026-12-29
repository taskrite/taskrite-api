# How migrations are executed

How to run the migrator is described in [database.md](database.md). This page explains what it records and why it
sometimes refuses to continue. It applies to SQL Server.

## History

A migration file never changes after it was released. The migrator stores the checksum of every applied file in
`SchemaMigrations` and stops when the history has a gap, an unknown entry or a different checksum. There is no
option that skips this check.

Each migration runs in one transaction together with its history record, so a failed migration leaves neither schema
changes nor a record. Migrations that were applied before it stay applied; there is no automatic downgrade.

## Repaired migrations

Three released files cannot be executed as they are: `0037` (objects used in the batch that creates them), `0038` (an
expression inside dynamic SQL) and `0042` (`nvarchar(6002)`). The files stay unchanged. `MigrationExecution` repairs
the SQL when it runs, and checks the digest of both the file and the result.

`SchemaMigrationExecutionsV1` therefore records two checksums for every migration: the file and the SQL that was
executed. Databases that were migrated before this table existed have no such records, and none are added later.

## Existing databases

1. Take a backup you have tested.
2. Run `status` and `reconcile --dry-run` with the migrator of the release you want to install. Both only read.
3. Rehearse the upgrade on a restored copy.
4. Run `migrate`. Files that are already applied are skipped.

If the history does not match, or objects exist that no applied migration created, find out how the database came to
differ. Do not add history records by hand.

## Permissions of the API

The database user of the API needs to read schema metadata and to read and write application data. It does not need
`VIEW SERVER STATE`. Deny it INSERT, UPDATE and DELETE on `SchemaMigrations`, `SchemaMigrationExecutionsV1` and
`TaskConcurrencyPolicyV1`, and run the migrator as a different user.

## Concurrency check for tasks

Migrations `0045` to `0047` add a revision check that rejects task changes based on outdated data. It is installed
but off. It is active only when `TaskConcurrencyPolicyV1.Enforced` is 1 and `Tasks:GlobalConcurrency:Enabled` is
`true`. `TaskWriterCoverage` lists which operations support it. Creating Git branches and recovering them support it
only partly, so test these first if you want to turn it on.
