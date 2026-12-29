# Database tests

These tests call the repositories and services of the API against a real database, SQL Server or PostgreSQL. Each run creates a new database with the migrator and removes it at the end.

Start the servers once. Use a password of your own:

```powershell
$password = "<a strong password>"
docker run -d --name taskrite-test-sql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$password" -p 127.0.0.1:51433:1433 mcr.microsoft.com/mssql/server:2022-latest
docker run -d --name taskrite-test-postgres -e "POSTGRES_PASSWORD=$password" -p 127.0.0.1:55432:5432 postgres:18-alpine
```

Then run the tests on both:

```powershell
$env:TASKRITE_TEST_PROVIDER = "SqlServer"
$env:TASKRITE_TEST_SERVER = "Server=127.0.0.1,51433;User ID=sa;Password=$password;Encrypt=True;TrustServerCertificate=True"
dotnet test Tests/TaskRite.Api.DatabaseTests

$env:TASKRITE_TEST_PROVIDER = "PostgreSql"
$env:TASKRITE_TEST_SERVER = "Host=127.0.0.1;Port=55432;Username=postgres;Password=$password"
dotnet test Tests/TaskRite.Api.DatabaseTests
```

A new query needs a test here that runs it and checks what it returns. Code that relies on a lock needs a test with parallel calls.
