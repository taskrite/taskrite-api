using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit.Runners;

var role = args[0];
var run = args[1];
Environment.SetEnvironmentVariable("TASKRITE_DOCKER_TEST_RUN", run);
Environment.SetEnvironmentVariable("TASKRITE_DOCKER_TEST_ROLE", role);
var deadline = DateTime.UtcNow.AddSeconds(30);
while (!File.Exists("/tmp/admission.json.sig") && DateTime.UtcNow < deadline)
    await Task.Delay(100);
try
{
    var grant = DockerTestEnvironment.Require();
    if (role == "admission-probe")
    {
        // Existing admission/target-policy checks, no SQL connection.
        var rejected = 0;
        foreach (var pair in new[]
        {
            ("host.docker.internal,1433", grant.Catalog),
            ("127.0.0.1,1433", "TaskRite_Legacy"),
            ("127.0.0.1,1433", "master"),
            ("127.0.0.1,1433", "TaskRite_Docker_" + new string('a', 32) + "_Test")
        })
        {
            try
            {
                DockerAdmission.Target(grant, pair.Item1, pair.Item2);
                throw new Exception("Unsafe target accepted");
            }
            catch (InvalidOperationException)
            {
                rejected++;
            }
        }
        foreach (var field in new[] { "login", "password", "catalog", "source" })
        {
            var target = new SqlConnectionStringBuilder(DockerTestEnvironment.RootConnection);
            if (field == "login")
                target.UserID = "sa";
            if (field == "password")
                target.Password = "not-the-current-test-credential";
            if (field == "catalog")
                target.InitialCatalog = "TaskRite_Legacy";
            if (field == "source")
                target.DataSource = "host.docker.internal,1433";
            try
            {
                DockerTestEnvironment.Validate(target.ConnectionString);
                throw new Exception("Unsafe credential or target accepted");
            }
            catch (InvalidOperationException)
            {
                rejected++;
            }
        }
        if (Environment.GetEnvironmentVariable("TASKRITE_DOCKER_IDENTITY_PROBE") == "1")
        {
            await using var identity = new SqlConnection(DockerTestEnvironment.RootConnection);
            await identity.OpenAsync();
            await DockerTestEnvironment.VerifyActualAsync(identity);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { status = "ADMISSION_VERIFIED", rejected, grant.RunId }));
        return 0;
    }
    if (role == "bootstrap")
    {
        var password = Environment.GetEnvironmentVariable("HARNESS_SQL_ADMIN_PASSWORD")!;
        var cs = new SqlConnectionStringBuilder
        {
            DataSource = "127.0.0.1,1433",
            InitialCatalog = "master",
            UserID = "sa",
            Password = password,
            TrustServerCertificate = true,
            Encrypt = true,
            ConnectTimeout = 2,
            Pooling = false
        };
        var until = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            try
            {
                await using var ready = new SqlConnection(cs.ConnectionString);
                await ready.OpenAsync();
                break;
            }
            catch (SqlException) when (DateTime.UtcNow < until)
            {
                await Task.Delay(1000);
            }
        }
        await using var master = new SqlConnection(cs.ConnectionString);
        await master.OpenAsync();
        var host = await master.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))");
        if (host != grant.SqlHostname)
            throw new InvalidOperationException("BLOCKED_SAFETY:SQL_CONTAINER_IDENTITY_MISMATCH");
        var clockOffset = await master.ExecuteScalarAsync<int>("SELECT DATEDIFF(minute,GETUTCDATE(),GETDATE())");
        if (clockOffset != 180)
            throw new InvalidOperationException("BLOCKED_ENVIRONMENT:SQL_TURKEY_WALL_CLOCK_REQUIRED");
        Console.WriteLine("SQL_WALL_CLOCK_UTC_OFFSET_MINUTES:" + clockOffset);
        var login = DockerTestEnvironment.Login;
        var testPassword = Environment.GetEnvironmentVariable("TASKRITE_DOCKER_TEST_PASSWORD")!;
        if (!Regex.IsMatch(testPassword, "^Aa1![a-f0-9]{48}$"))
            throw new InvalidOperationException("BLOCKED_SAFETY:SYNTHETIC_PASSWORD_REQUIRED");
        await master.ExecuteAsync($"""
            CREATE LOGIN [{login}] WITH PASSWORD='{testPassword}';
            ALTER SERVER ROLE dbcreator ADD MEMBER [{login}];
            CREATE DATABASE [{grant.Catalog}] COLLATE Turkish_CI_AS;
            ALTER AUTHORIZATION ON DATABASE::[{grant.Catalog}] TO [{login}];
            """);
        await using var sql = new SqlConnection(DockerTestEnvironment.RootConnection);
        await sql.OpenAsync();
        await sql.ExecuteAsync("""
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestRun',@value=@RunId;
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestNonce',@value=@Nonce;
            """, new { grant.RunId, grant.Nonce });
        var paths = new[]
        {
            "older-schema/tables.sql", "older-schema/check-constraints.sql",
            "older-schema/audit-and-file-checks.sql", "older-schema/additional-tables.sql",
            "older-schema/seed.sql", "older-schema/seed-second-role.sql", "older-schema/auth-trigger.sql"
        };
        var profile = Environment.GetEnvironmentVariable("TASKRITE_DOCKER_FIXTURE_PROFILE") ?? "legacy";
        if (profile == "canonical")
        {
            // A brand-new empty test DB only. Existing MigrationRunner writes its
            // own history; no reconciliation, fake history, or edited migration.
            await new MigrationRunner(Console.Out).RunAsync(new()
            {
                ConnectionString = DockerTestEnvironment.RootConnection,
                MigrationsDirectory = "/work/database/migrations"
            });
            Console.WriteLine(
                "CANONICAL_SCHEMA:"
                    + JsonSerializer.Serialize(await SchemaMetadataInventory.ReadAsync(sql, () => DockerAdmission.EnsureCurrent(grant))));
            // Snapshot canonical migrations before optional runtime test provisioning.
            await CurrentRuntimeFixture.NotificationDeliveryAsync(sql);
        }
        else if (profile is "legacy" or "stabilized")
        {
            foreach (var path in paths)
            {
                await sql.ExecuteAsync(await File.ReadAllTextAsync("/fixtures/" + path), commandTimeout: 120);
                Console.WriteLine("FIXTURE:" + path);
            }
            if (profile == "stabilized")
            {
                await CurrentRuntimeFixture.MailAndCredentialsAsync(sql);
                await CurrentRuntimeFixture.CalendarClaimsAsync(sql);
                await CurrentRuntimeFixture.RemoteControlAsync(sql);
                await CurrentRuntimeFixture.RecentMigrationsAsync(sql);
                await CurrentRuntimeFixture.NotificationDeliveryAsync(sql);
            }
        }
        else
            throw new InvalidOperationException("BLOCKED_SAFETY:UNKNOWN_FIXTURE_PROFILE");
        await DockerTestEnvironment.VerifyActualAsync(sql);
        Console.WriteLine(
            "RUNTIME_SCHEMA:"
                + JsonSerializer.Serialize(await SchemaMetadataInventory.ReadAsync(sql, () => DockerAdmission.EnsureCurrent(grant))));
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            status = "BOOTSTRAP_PASS",
            grant.RunId,
            grant.Catalog,
            actualSqlHost = host,
            profile,
            productionBackupUsed = false
        }));
        return 0;
    }
    // Fail closed before loading the existing xUnit assembly or starting its fixtures.
    await using (var identity = new SqlConnection(DockerTestEnvironment.RootConnection))
    {
        await identity.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(identity);
    }
    Environment.SetEnvironmentVariable("TASKRITE_INTEGRATION_TEST_CONNECTION", DockerTestEnvironment.RootConnection);
    Environment.SetEnvironmentVariable("TASKRITE_REPOSITORY_ROOT", "/work");
    var assembly = role == "integration" ? "TaskRite.Api.IntegrationTests.dll" : "TaskRite.DatabaseMigrator.Tests.dll";
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
        return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
    };
    var cases = new List<object>();
    var sync = new object();
    var failed = 0;
    var runnerErrors = 0;
    var skipped = 0;
    using var http = new HttpEvidence();
    using var complete = new ManualResetEventSlim();
    using var runner = AssemblyRunner.WithoutAppDomain(Path.Combine(AppContext.BaseDirectory, assembly));
    runner.OnTestStarting = info => http.CurrentTest = info.TestDisplayName;
    runner.OnTestPassed = info =>
    {
        lock (sync)
            cases.Add(new { name = info.TestDisplayName, status = "PASS", seconds = info.ExecutionTime });
        Console.WriteLine("TEST_PASS:" + info.TestDisplayName);
    };
    runner.OnTestFailed = info =>
    {
        Interlocked.Increment(ref failed);
        lock (sync)
            cases.Add(new
            {
                name = info.TestDisplayName,
                status = "FAIL",
                exception = info.ExceptionType,
                message = info.ExceptionMessage,
                stack = info.ExceptionStackTrace,
                seconds = info.ExecutionTime
            });
        Console.WriteLine("TEST_FAIL:" + info.TestDisplayName + ":" + info.ExceptionMessage);
    };
    runner.OnTestSkipped = info =>
    {
        Interlocked.Increment(ref skipped);
        lock (sync)
            cases.Add(new { name = info.TestDisplayName, status = "BLOCKED", reason = info.SkipReason });
    };
    runner.OnErrorMessage = info =>
    {
        Interlocked.Increment(ref runnerErrors);
        Console.WriteLine("RUNNER_ERROR:" + info.ExceptionMessage);
    };
    runner.OnExecutionComplete = info =>
    {
        Console.WriteLine(
            "XUNIT_SUMMARY:" + JsonSerializer.Serialize(new { info.TotalTests, info.TestsFailed, info.TestsSkipped, info.ExecutionTime }));
        complete.Set();
    };
    var options = new AssemblyRunnerStartOptions { Parallel = false, MaxParallelThreads = 1, DiagnosticMessages = true };
    var selectedType = Environment.GetEnvironmentVariable("TASKRITE_DOCKER_TEST_CLASS");
    if (!string.IsNullOrEmpty(selectedType))
        options.TypesToRun = selectedType.Split(';', StringSplitOptions.RemoveEmptyEntries);
    // The unchanged missing-native-sandbox assertion runs on the unsigned host
    // before SQL startup (host adapter requires exactly one passing TRX case).
    // In the admitted process the sandbox is present, so run every OTHER case here.
    const string nativeCase = "TaskRite.DatabaseMigrator.Tests.SafeMigrationTests.MissingNativeSandboxBlocksBeforeTestDatabaseCreation";
    var nativeRedirects = 0;
    if (role == "migrator")
        runner.TestCaseFilter = test =>
        {
            if (test.DisplayName == nativeCase)
            {
                Interlocked.Increment(ref nativeRedirects);
                return false;
            }
            return true;
        };
    runner.Start(options);
    if (!complete.Wait(TimeSpan.FromMinutes(28)))
        throw new InvalidOperationException("BLOCKED_ENVIRONMENT:SUITE_DEADLINE");
    if (role == "migrator" && nativeRedirects != 1)
        throw new InvalidOperationException("NATIVE_CONTEXT_REDIRECT_COVERAGE_MISMATCH");
    Console.WriteLine("NATIVE_CONTEXT_REDIRECTS:" + nativeRedirects);
    Console.WriteLine("TEST_RESULTS:" + JsonSerializer.Serialize(cases));
    return cases.Count > 0 && failed == 0 && runnerErrors == 0 && skipped == 0 ? 0 : 1;
}
catch (Exception e)
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        status = "BLOCKED",
        error = e.GetType().FullName,
        message = e.Message,
        stack = e.StackTrace
    }));
    return 41;
}
