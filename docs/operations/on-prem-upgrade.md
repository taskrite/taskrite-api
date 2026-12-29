# TaskRite On-Prem Upgrade

## Upgrade runbook

1. Announce the maintenance window and stop new traffic to the API.
2. Take and verify a backup of the target database.
3. Deploy the new API and migrator package to the server.
4. Run `TaskRite.DatabaseMigrator status --connection "<connection string>"`.
5. Review pending migrations and confirm the target database name.
6. Run `TaskRite.DatabaseMigrator migrate --connection "<connection string>"`.
7. Start the API service.
8. Check `/health/live`, `/health/ready`, authentication, task workflows, support ticket workflows, and chat/product access paths.
9. Keep the backup until the release has passed operational validation.

## Rollback

If migration fails before completion, keep the API stopped, inspect the migrator output, and restore from the verified backup if the database is in an uncertain state. If the API release must be rolled back after successful migrations, restore the backup and redeploy the previous API version. Do not delete rows from `dbo.SchemaMigrations` or edit migration files to force a rollback.

## Forward fixes

For non-destructive production fixes, prefer a new forward migration with a higher sequence number. Applied migrations remain immutable so checksum validation continues to protect every environment.
