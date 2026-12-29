# TaskRite Release Runbook

## Supported on-prem shape

The supported baseline deployment is TaskRite API, TaskRite web static build, SQL Server or PostgreSQL, optional RabbitMQ, stateful file storage for uploads, customer-provided configuration, and a reverse proxy such as IIS or Nginx. Kubernetes, MSI installers, and automated cloud backup products are outside the current release model.

## Canonical package

Create a release archive with:

```powershell
scripts/package-release.ps1 -Version <version> -WebPath <path-to-taskrite-web>
```

The package contains `api/`, `web/`, `migrator/`, `database/migrations/`, `config/`, `docs/operations/`, `scripts/`, `VERSION`, and `checksums.sha256`. It must not contain production secrets, customer config, `.env`, private keys, or `appsettings.Production.json`.

When deployed behind IIS, Nginx, or a container ingress, configure `ReverseProxy:TrustedProxies` or `ReverseProxy:TrustedNetworks` with the exact proxy IP/CIDR. TaskRite ignores forwarded headers from arbitrary clients by default; only loopback is trusted without explicit configuration.

The application SQL login must point at and be authorized only for the intended TaskRite application database. Runtime SQL must not rely on deployment database qualifiers; use the connection string database plus `dbo` schema references so same-instance customer databases stay isolated.

## Upgrade sequence

1. Verify the release archive checksum.
2. Read `VERSION` and confirm the expected schema migration.
3. Run `TaskRite.DatabaseMigrator status` against the target database.
4. Create a full database backup (SQL Server: with checksum).
5. Run `RESTORE VERIFYONLY` against the backup.
6. Copy the backup off-host or to protected storage.
7. Stop or drain the current API and web traffic for a maintenance-window deployment.
8. Run `TaskRite.DatabaseMigrator migrate` from the release package.
9. Deploy/start the new API package and web build.
10. Check `/health/live` and `/health/ready`.
11. Run smoke checks: login, dashboard load, product load, task list, support tickets, GitLab configuration retained where used.

## Rollback decision

If migration fails before schema changes complete, keep the app stopped, inspect the migration error, fix forward if safe, or restore the verified backup. If migration succeeds but the new application fails, choose between a forward hotfix and a full rollback. Full rollback means restore the database backup and redeploy the previous compatible application package. Old app plus new schema is not guaranteed.

## Release checklist

- Release archive checksum verified.
- `VERSION` reviewed.
- Database backup completed.
- Backup verified with `RESTORE VERIFYONLY`.
- Required encryption keys backed up separately.
- `AdminAuth:RequireMfa=true` and `AdminAuth:MfaSecretProtection:EncryptionKey` supplied from the deployment secret store.
- Admin MFA seeds are provisioned out-of-band and stored protected in `System_Admin_Users.MfaSecretProtected`; missing MFA fails closed when production MFA is required.
- Stateful upload directories backed up.
- Migrator status reviewed.
- Migration completed.
- `/health/ready` healthy.
- Web reachable.
- Critical smoke checks passed.
