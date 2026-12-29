# Backend layers

The API is one deployable application split into three projects.

| Project | Contains |
| --- | --- |
| `TaskRite.Api` (repository root) | Controllers, SignalR hubs, middleware, health checks and startup |
| `src/TaskRite.Api.Infrastructure` | SQL, messaging, files and calls to external systems |
| `src/TaskRite.Api.Application` | Business rules, use cases, interfaces, request and response models, validation. Rules that are part of an SQL transaction live in Infrastructure |

`src/TaskRite.DatabaseMigrator`, `src/TaskRite.GitLabTokenMigrator` and `src/TaskRite.StorageMigrator` are separate command line tools.

## Dependency direction

```text
Api -> Infrastructure -> Application
Api -> Application
```

- Application does not reference SQL clients, SignalR hubs or controllers.
- Infrastructure does not reference controllers.
- Controllers and `GeneralHub` do not open SQL connections. `BackendHygieneRatchetTests` checks this.
- Services send realtime events through `IRealtimeNotifier`, not through the hub.

## Where new code goes

Each layer is divided by feature (`Tasks`, `Chat`, `SupportTickets`, ...). Use the same feature folder name in every layer.

There are two service styles. Simple features have a service in Application and a repository in Infrastructure. Features whose rules live in SQL transactions, such as tasks and chat, have their service in Infrastructure behind an interface in Application. Follow the style the feature already uses.

Services are registered in `DependencyInjection.cs` of their project. Larger features have their own registration file, for example `Chat/ChatRegistration.cs`. Web concerns are registered in `Extensions/`.

## Queries for two databases

The API runs on SQL Server and PostgreSQL. A query is written once. PostgreSQL gets the SQL Server functions and types it needs, such as `SYSUTCDATETIME()`, `ISNULL` and `datetime2`, from the first file in `database/postgresql/migrations`. The pieces that differ come from `SqlDialect`, for example:

```csharp
var d = connection.Dialect();
var sql = $"SELECT {d.Top("@Take")} Id FROM dbo.Tasks t {d.Hint("UPDLOCK,HOLDLOCK")} WHERE t.ProductId = @ProductId ORDER BY Id {d.Limit("@Take")} {d.ForUpdate("t")}";
```

- Open connections with `TaskRiteDatabase` and use `DbConnection` and `DbTransaction`. `DatabaseErrors` tells what a `DbException` means.
- Write `CAST` instead of `CONVERT`, `CONCAT` instead of `+` between texts, `INSERT INTO` and `DELETE FROM`, and drive steps from C# instead of `DECLARE` and `IF`. `PortableSqlTests` finds what only one database understands.
- `COUNT` and `SUM` return larger types on PostgreSQL. Cast them when the target is an `int`.
- **Locks:** `BeginLockingTransactionAsync` is serializable on SQL Server, where every row that was read stays locked. On PostgreSQL nothing is locked by reading. Lock the rows a decision rests on with `ForUpdate` or `ForShare`, and rows that may not exist yet with `transaction.LockAsync`.
- After a failed statement PostgreSQL refuses the rest of the transaction. Set a savepoint before a statement that may fail.
