# TaskRite On-Prem Install

## Prerequisites

Install SQL Server or PostgreSQL 18, .NET 10 runtime, and the TaskRite API package. Provision an application database and least-privilege SQL login, or allow the migrator operator account to create the database with `--create-database`. The login of the API needs to read and write rows in the schemas `dbo` and `messaging`; only the migrator changes tables.

Required configuration should be supplied through environment variables or deployment secrets, not edited into source files. Set `Installation__TimeZone` to the time zone of the organisation; without it days begin at midnight UTC. At minimum set `ConnectionStrings__Default`, `ConnectionStrings__Dashboard`, `Jwt__SecretKey`, `Jwt__Issuer`, `Jwt__Audience`, `GitLab__TokenProtection__EncryptionKeyId`, `GitLab__TokenProtection__EncryptionKey`, the `Auth__LoginOtp__*` and `Auth__RecoverySecrets__*` keys, `AdminAuth__RequireMfa=true` and `AdminAuth__MfaSecretProtection__EncryptionKey`. `config/env.example` lists all of them. The SMTP server is stored in `dbo.Smtp_Settings`. If RabbitMQ is enabled, set the `Messaging__RabbitMQ__*` values including password.

## Install steps

1. Deploy the API package to the server.
2. Configure connection strings and secrets.
3. Run `TaskRite.DatabaseMigrator status` against the target database.
4. Run `TaskRite.DatabaseMigrator migrate --create-database` for a fresh install, or omit `--create-database` if the database already exists.
5. Start the API service.
6. Check `/health/live` and `/health/ready`.
7. Confirm the latest migration appears in `dbo.SchemaMigrations`.

The API should not be started against an empty database before the migrator has completed successfully.
