# TaskRite API

[![Backend Quality](https://github.com/taskrite/taskrite-api/actions/workflows/backend-quality.yml/badge.svg)](https://github.com/taskrite/taskrite-api/actions/workflows/backend-quality.yml) [![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue)](LICENSE)

TaskRite API is the backend of TaskRite, a workspace for teams that plan work, support customers and talk to each other in one place. It is an ASP.NET Core application on .NET 10 with SQL Server or PostgreSQL.

The browser client is a separate project, [**TaskRite Web**](https://github.com/taskrite/taskrite-web). See [Connecting the web client](#connecting-the-web-client). The website of TaskRite is <https://taskrite.com.tr>.

![Task board with a running sprint](docs/screenshots/board.png)

| Calendar | Customer support |
| --- | --- |
| ![Calendar in week view](docs/screenshots/calendar.png) | ![Customer support desk with an open request](docs/screenshots/customer-support.png) |

## Features

- **Tasks:** boards, backlog, sprints, comments, history and attachments
- **Planning:** calendar, personal to-dos, time tracking and delivery control
- **Customer support:** support tickets and a customer portal
- **Communication:** group chat, notifications and voice call signalling over SignalR
- **GitLab:** repositories, merge requests and pipelines next to your tasks
- **Administration:** products, departments, roles and permissions

API responses and e-mails are in English. The web client shows its interface and the notifications in English or Turkish. Everyone sees times in the time zone of their own device. One setting decides when a day begins for the whole installation, see [Time zone](#time-zone).

## Quick start with Docker

This runs all of TaskRite on your computer: the database, the API, the web client and a mail catcher. You need Git, Docker with Compose, and about 4 GB of free memory. Download both projects into folders next to each other:

```bash
git clone https://github.com/taskrite/taskrite-api.git
git clone https://github.com/taskrite/taskrite-web.git
cd taskrite-api
```

Choose the database before the first start. SQL Server is the default. For PostgreSQL, create a file named `.env` next to `compose.yaml`, saved as UTF-8, with this line:

```text
TASKRITE_DATABASE=postgresql
```

In Windows PowerShell, `Set-Content .env "TASKRITE_DATABASE=postgresql" -Encoding ascii` does that. A file written with `>` there is UTF-16, which Docker Compose cannot read.

In the folder of this project, run:

```bash
docker compose up -d
```

The first start builds the images and takes a few minutes. Then open <http://localhost:3000> and create a workspace. No mail leaves your computer: the verification link and the login codes arrive at <http://localhost:8025>.

Apart from the [time zone](#time-zone), which is UTC until you set it, there is nothing to configure. The first start creates random passwords and keys, creates the database and points the API at the mail catcher. With SQL Server, starting it accepts the [license terms of SQL Server](https://go.microsoft.com/fwlink/?linkid=857698), whose free Express edition is used. PostgreSQL has no terms to accept and also runs on ARM processors.

| Task | Command |
| --- | --- |
| Stop, keep all data except the caught mails | `docker compose down` |
| Update after you pulled new code | `docker compose up -d --build` |
| See what the API reports | `docker compose logs api` |
| Remove everything, **including all data** | `docker compose down --volumes` |

To change a setting, put it in a file named `.env` next to `compose.yaml` and run `docker compose up -d --build`:

| Setting | Default | Purpose |
| --- | --- | --- |
| `TASKRITE_DATABASE` | `sqlserver` | `sqlserver` or `postgresql`. Each has its own data: changing it later starts with an empty database |
| `TASKRITE_TIME_ZONE` | `UTC` | Where the installation is, for example `Europe/Berlin` or `America/New_York`, see [Time zone](#time-zone) |
| `TASKRITE_WEB_SOURCE` | `../taskrite-web` | Folder or Git address of TaskRite Web |
| `TASKRITE_PORT` | `3000` | Port of the web client. Change `TASKRITE_URL` with it |
| `TASKRITE_URL` | `http://localhost:3000` | Address people open, used for links in e-mails |
| `TASKRITE_MAIL_PORT` | `8025` | Port of the mail catcher |
| `TASKRITE_MODE` | `SaaS` | `SaaS` or `Enterprise`, see [Deployment modes](#deployment-modes) |
| `TASKRITE_PLAN_LIMITS` | `off` | `on` gives every new account the limited free plan, see [Plan limits](#plan-limits) |
| `TASKRITE_SQL_EDITION` | `Express` | SQL Server edition or product key |

The SQL statements in this README work on both databases. Open a prompt with one of these commands. In SQL Server, end each statement with `GO` on its own line.

```bash
# SQL Server
docker compose exec database bash /setup/sql.sh
# PostgreSQL
docker compose exec database psql -U postgres -d taskrite
```

**For other people to use it**, two things have to change. The ports are only open on your own computer, and signing in needs HTTPS on every address except `localhost`. So put a reverse proxy that handles HTTPS and sends `X-Forwarded-Proto` in front of the web port, and set `TASKRITE_URL` to the public address. Then replace the mail catcher with your mail server:

```sql
UPDATE dbo.Smtp_Settings
SET Host = N'smtp.example.com', Port = 587, Username = N'<user>', Password = N'<password>', Enable_Ssl = 1, From_Email = N'taskrite@example.com';
```

Back up the volumes `sql-data` (or `postgres-data`), `api-data` and `secrets` together. Without `secrets`, encrypted data such as GitLab tokens cannot be read again. On computers with an ARM processor SQL Server runs in emulation, which is slower and not supported by Microsoft.

## Getting started without Docker Compose

This is the setup for working on the code. You need:

- the .NET SDK version in [`global.json`](global.json)
- SQL Server 2022 or later, or PostgreSQL 18 or later
- an SMTP server, because registration and every login send an e-mail

The commands below use PowerShell and start the database and a local mail catcher with Docker. Use a password of your own.

### 1. Start the database and the mail catcher

```powershell
$password = "<a strong password>"
docker run -d --name taskrite-sql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$password" -p 127.0.0.1:1433:1433 mcr.microsoft.com/mssql/server:2022-latest
# or: docker run -d --name taskrite-postgres -e "POSTGRES_PASSWORD=$password" -p 127.0.0.1:5432:5432 postgres:18-alpine
docker run -d --name taskrite-mail -p 127.0.0.1:1025:1025 -p 127.0.0.1:8025:8025 axllent/mailpit
```

### 2. Set the configuration

The API reads its settings from environment variables. Set them in the terminal you use for the next steps:

```powershell
function New-Key { $bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); [Convert]::ToBase64String($bytes) }

$env:ConnectionStrings__Default = "Server=127.0.0.1,1433;Database=TaskRite;User ID=sa;Password=$password;Encrypt=True;TrustServerCertificate=True"
# or, for PostgreSQL:
# $env:Database__Provider = "PostgreSql"
# $env:ConnectionStrings__Default = "Host=127.0.0.1;Port=5432;Database=taskrite;Username=postgres;Password=$password"
$env:ConnectionStrings__Dashboard = $env:ConnectionStrings__Default
$env:Jwt__SecretKey = New-Key
$env:GitLab__TokenProtection__EncryptionKey = New-Key
$env:Checkout__TaxIdentifier__EncryptionKey = New-Key
$env:Checkout__TaxIdentifier__LookupKey = New-Key
$env:Auth__LoginOtp__ActiveKeyId = "v1"
$env:Auth__LoginOtp__Keys__v1 = New-Key
$env:Auth__RecoverySecrets__ActiveKeyId = "v1"
$env:Auth__RecoverySecrets__Keys__v1 = New-Key
```

`New-Key` makes a new random key each time. For an installation you want to keep, store the keys: data encrypted with a lost key cannot be read again.

### 3. Create the database

```powershell
dotnet run --project src/TaskRite.DatabaseMigrator -- migrate --create-database
```

A new SQL Server container needs up to a minute before it accepts connections. If the command reports a connection error, wait a moment and run it again.

The API does not update the database schema itself. Run the migrator before each new version. See [`docs/operations/database.md`](docs/operations/database.md).

### 4. Set the mail server

The SMTP server is stored in the database. Open a prompt in the new database, or use any SQL client:

```powershell
docker exec -it -e "SQLCMDPASSWORD=$password" taskrite-sql /opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -d TaskRite
# or: docker exec -it taskrite-postgres psql -U postgres -d taskrite
```

Then run this for the local mail catcher. In SQL Server, end it with `GO` on its own line:

```sql
INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name)
VALUES (N'localhost', 1025, N'', N'', 0, N'taskrite@localhost', N'TaskRite');
```

### 5. Start the API

```powershell
dotnet run --launch-profile https
```

The API listens on <https://localhost:7248> and <http://localhost:5197>. <http://localhost:5197/health/ready> shows whether it is ready. Trust the development certificate once with `dotnet dev-certs https --trust`.

### 6. Start the web client

Follow [Getting started](https://github.com/taskrite/taskrite-web#getting-started) in the README of TaskRite Web, with `VITE_API_BASE_URL=https://localhost:7248`. Then open <http://localhost:3000>, register, and find the verification link and the login codes in the mail catcher at <http://localhost:8025>.

To remove the containers and their data again, run `docker rm --force --volumes taskrite-sql taskrite-mail` (or `taskrite-postgres`).

## Configuration

[`config/env.example`](config/env.example) lists the settings for a production server. Outside Development the API refuses to start while a required key is missing. The most important ones:

| Setting | Purpose |
| --- | --- |
| `Database__Provider` | `SqlServer` (default) or `PostgreSql` |
| `ConnectionStrings__Default`, `ConnectionStrings__Dashboard` | Connections to the database server, normally the same database |
| `Deployment__Mode` | `SaaS` or `Enterprise`, see below |
| `Installation__TimeZone` | Where the installation is, for example `America/New_York`. `UTC` when it is not set, see below |
| `App__FrontendBaseUrl` | Address of the web client, used for CORS and for links in e-mails |
| `Jwt__SecretKey` | Signs access tokens, at least 32 characters |
| `Auth__LoginOtp__*`, `Auth__RecoverySecrets__*` | Keys for login codes and password reset codes |
| `GitLab__TokenProtection__EncryptionKey` | Encrypts stored GitLab tokens |
| `Checkout__TaxIdentifier__*` | Encrypts tax numbers and makes them searchable |

Keep secrets in environment variables or a secret store, never in `appsettings.json`. Settings for voice calls, which are off by default, are in [`.env.example`](.env.example). RabbitMQ is optional, see [`RABBITMQ_SETUP.md`](RABBITMQ_SETUP.md).

### Time zone

People see the times of messages, tickets and events in the time zone of their own device. Some things need one calendar for everybody: which tasks are due today, when a reminder is sent, the days on the dashboard and in a sprint, and the times written into e-mails. For these the API uses the time zone of the installation. Set it to the place where your team works, as `TASKRITE_TIME_ZONE` with Docker Compose or as `Installation__TimeZone` without it:

```text
TASKRITE_TIME_ZONE=America/New_York
```

Use a name from the [list of time zones](https://en.wikipedia.org/wiki/List_of_tz_database_time_zones). The API does not start with a name it does not know. You can change the setting later, no data has to be converted. [`docs/time-zone-policy.md`](docs/time-zone-policy.md) explains how dates and times are stored.

### Deployment modes

- **SaaS:** people register themselves and get their own account. This is the default in `appsettings.json`.
- **Enterprise:** one organisation. Self-registration is off, and an administrator creates the users.

An Enterprise installation needs a first administrator. Start the API once with `Deployment__Mode=SaaS`, while it is not reachable from outside, and register that user. Then allow the user to manage others and restart with `Deployment__Mode=Enterprise`:

```sql
INSERT INTO dbo.Enterprise_UserManagement_Grants (UserId, IsEnabled, GrantedByOperator, ChangeReason)
SELECT ID, 1, N'setup', N'First administrator' FROM dbo.Users WHERE Username = N'<username>';
```

### Plan limits

With Docker Compose there are no plan limits, and the customer portal is on. Set `TASKRITE_PLAN_LIMITS=on` if you offer TaskRite to others as a service and want the limits below.

Without Docker Compose they always apply in SaaS mode. Every new account gets the free plan: 3 products, 5 users, 10 departments, 512 MB of files with at most 10 MB each, and no customer portal. The limits are rows in `dbo.PlanFeatures`, so you can change them. `NULL` in `LimitValue` means unlimited:

```sql
UPDATE dbo.PlanFeatures SET LimitValue = 50
WHERE PlanId = (SELECT Id FROM dbo.Plans WHERE Code = N'free') AND FeatureKey IN (N'MaxProducts', N'MaxUsers');

UPDATE dbo.PlanFeatures SET IsEnabled = 1
WHERE PlanId = (SELECT Id FROM dbo.Plans WHERE Code = N'free') AND FeatureKey = N'Customer_Ticket';
```

Enterprise mode has no plan limits.

### Payments

TaskRite needs no payments to run. The billing pages come from the service it was built for: plan prices are in Turkish lira, orders are only possible for billing profiles in Turkey, and checkout is closed in SaaS mode. To sell subscriptions to others, connect a payment provider and prices of your own.

## Connecting the web client

Set `VITE_API_BASE_URL` in TaskRite Web to the address of this API, for example `https://localhost:7248`, and use the same deployment mode on both sides. The client runs on <http://localhost:3000> during development, which this API allows by default.

## Running in production

- [Docker Compose](#quick-start-with-docker) for a single server
- [Installation](docs/operations/on-prem-install.md) and [upgrade](docs/operations/on-prem-upgrade.md)
- [Migrations](docs/operations/database.md) and [how they are executed](docs/operations/migration-execution.md)
- [Security notes](docs/operations/security-hardening.md) and [client addresses behind a proxy](docs/operations/client-ip.md)
- [Backup and recovery](docs/operations/disaster-recovery.md)
- [Logs and health checks](docs/operations/observability.md) and [metrics](docs/operations/metrics.md)
- [Release packages](docs/operations/release.md)

In SaaS mode run one API instance per database; a second one refuses to start. Running several needs Redis and shared storage, see [`docs/operations/realtime-revocation.md`](docs/operations/realtime-revocation.md).

## Development

[`docs/backend-layers.md`](docs/backend-layers.md) explains the projects, the direction of dependencies and where new code goes.

```powershell
dotnet build TaskRite.Api.sln
dotnet test Tests/TaskRite.Api.Tests/TaskRite.Api.Tests.csproj
```

Queries have to work on SQL Server and PostgreSQL. [`Tests/TaskRite.Api.DatabaseTests`](Tests/TaskRite.Api.DatabaseTests/README.md) runs them on both, and [`docs/backend-layers.md`](docs/backend-layers.md) explains how to write them.

The integration and migrator tests run against a disposable SQL Server in Docker, see [`test-infrastructure/security-ci/README.md`](test-infrastructure/security-ci/README.md). Never point tests at a database you want to keep.

## Contributing

Bug reports and pull requests are welcome. [`CONTRIBUTING.md`](CONTRIBUTING.md) explains how. Please report security problems privately, see [`SECURITY.md`](SECURITY.md).

## License

Copyright (C) 2026 TaskRite

TaskRite API is free software, licensed under the GNU Affero General Public License, version 3 only (`AGPL-3.0-only`). It comes with no warranty. The full text is in [`LICENSE`](LICENSE).

In short, you may use, change and share it, including commercially. If you distribute it, or let people use a modified version over a network, you must offer those people the source code of your version under the same license. The license text is what counts, not this summary.

NuGet packages keep their own licenses.
