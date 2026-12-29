using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.DatabaseMigrator.Tests;

public sealed class SafeMigrationTests
{
    private static string Migrations => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../database/migrations"));

    private const string History =
        "CREATE TABLE dbo.SchemaMigrations(MigrationId nvarchar(200) NOT NULL PRIMARY KEY,Checksum char(64) NOT NULL,AppliedAtUtc datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME(),DurationMs int NOT NULL)";

    [Theory]
    [InlineData("reconcile --apply")]
    [InlineData("reconcile --write")]
    [InlineData("reconcile --approve")]
    [InlineData("reconcile --apply=true")]
    [InlineData("reconcile --create-database")]
    [InlineData("migrate --dry-run")]
    [InlineData("migrate --unknown")]
    [InlineData("status --connection")]
    public void UnsafeOrAmbiguousCliFlagsFailBeforeConnection(string args)
        => Assert.Throws<ArgumentException>(() => MigrationCliArguments.Parse(args.Split(' ')));

    [Fact]
    public void DefaultCliIsReadonlyAndExplicitDryRunWorks()
    {
        Assert.Equal("status", MigrationCliArguments.Parse(Array.Empty<string>()).Command);
        Assert.Equal("reconcile", MigrationCliArguments.Parse(new[] { "reconcile", "--dry-run" }).Command);
    }

    [Fact]
    public async Task UnbalancedScriptCannotCommitTheRunnerTransaction()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_bad", "CREATE TABLE dbo.Leak(Id int); COMMIT TRANSACTION;"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables"));
    }

    [Fact]
    public async Task FreshInstallAndSecondRunPreserveExactDiscoveredHistory()
    {
        var expected = MigrationDiscovery.Discover(Migrations);
        Assert.NotEmpty(expected);
        await using var db = await TestDb.Create();
        await db.Run(Migrations);
        Assert.Equal(expected.Count, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations"));
        var before = await db.HistorySnapshot();
        using (var snapshot = JsonDocument.Parse(before))
            Assert.Equal(expected.Select(m => m.MigrationId + ":" + m.Checksum).Order(StringComparer.Ordinal),
                snapshot.RootElement
                    .EnumerateArray()
                    .Select(m => m.GetProperty("MigrationId").GetString() + ":" + m.GetProperty("Checksum").GetString())
                    .Order(StringComparer.Ordinal));
        await db.Run(Migrations);
        Assert.Equal(before, await db.HistorySnapshot());
        var report = await db.Audit(Migrations);
        Assert.Equal(
            "METADATA_CONTRACT_MATCHED_DATA_NOT_VERIFIED",
            Find(report, "0031_support_ticket_task_links_contract").GetProperty("Schema").GetString());
        Assert.All(
            report.RootElement.GetProperty("Migrations").EnumerateArray(),
            m => Assert.False(m.GetProperty("EligibleForHistoryWrite").GetBoolean()));
    }

    [Fact]
    public async Task LaterZeroChecksumStopsBeforeEarlierPendingDDL()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "CREATE TABLE dbo.Early(Id int);"), ("0002_second", "SELECT 2;"));
        await db.Sql(History + "; INSERT SchemaMigrations VALUES('0002_second',REPLICATE('0',64),SYSUTCDATETIME(),0)");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Contains("checksum differs", ex.Message);
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='Early'"));
        Assert.Equal(1, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations WHERE Checksum=REPLICATE('0',64)"));
    }

    [Theory]
    [InlineData("Existing")]
    [InlineData("SchemaMigrationsShadow")]
    public async Task ExistingObjectsWithoutHistoryNeverBootstrap(string table)
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "CREATE TABLE dbo.Existing(Id int);"));
        // Theory values are fixed identifiers, never a connection/config supplied target.
        await db.Sql($"CREATE TABLE dbo.[{table}](Id int); INSERT dbo.[{table}] VALUES(73)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Equal(73, await db.Scalar($"SELECT Id FROM dbo.[{table}]"));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='SchemaMigrations'"));
    }

    [Fact]
    public async Task HistoryGapIsNotReplayed()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "CREATE TABLE dbo.Early(Id int);"), ("0002_second", "SELECT 2;"));
        await db.Sql(History);
        await db.Record(MigrationDiscovery.Discover(scripts.Path)[1]);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Contains("History gap", ex.Message);
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='Early'"));
    }

    [Fact]
    public async Task ManualPendingMigrationRefusesReplayBeforeAnyPendingWork()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "CREATE TABLE dbo.First(Id int);"));
        await db.Run(scripts.Path);
        scripts.Add("0002_next", "CREATE TABLE dbo.Next(Id int);");
        scripts.Add("0003_manual", "CREATE TABLE dbo.Manual(Id int);");
        await db.Sql("CREATE TABLE dbo.Manual(Id int); INSERT dbo.Manual VALUES(91)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='Next'"));
        Assert.Equal(91, await db.Scalar("SELECT Id FROM Manual"));
        Assert.Equal(1, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations"));
    }

    [Fact]
    public async Task FailedLaterBatchRollsBackDDLAndData()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(
            ("0001_failure", "CREATE TABLE dbo.Partial(Id int); INSERT dbo.Partial VALUES(3);\nGO\nTHROW 50991,'forced failure',1;"));
        await Assert.ThrowsAsync<SqlException>(() => db.Run(scripts.Path));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='Partial'"));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations"));
    }

    [Fact]
    public async Task HistoryInsertFailureRollsBackScriptsOwnCommittedNestedTransaction()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_failure", "BEGIN TRANSACTION; CREATE TABLE dbo.Partial(Id int); COMMIT TRANSACTION;"));
        await db.Sql(History + "; ALTER TABLE dbo.SchemaMigrations ADD CONSTRAINT RejectHistory CHECK(MigrationId <> '0001_failure')");
        await Assert.ThrowsAsync<SqlException>(() => db.Run(scripts.Path));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='Partial'"));
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations"));
    }

    [Fact]
    public async Task SecondRunnerFailsWhileFirstOwnsSessionLock()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_slow", "WAITFOR DELAY '00:00:02'; CREATE TABLE dbo.SingleRun(Id int);"));
        var writer = new SignallingWriter();
        var first = new MigrationRunner(writer).RunAsync(db.Options(scripts.Path));
        await writer.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        Assert.Contains("holds the database lock", ex.Message);
        await first;
        await db.Run(scripts.Path);
        Assert.Equal(1, await db.Scalar("SELECT COUNT(*) FROM SchemaMigrations"));
    }

    [Fact]
    public async Task StatusAndReconcileNeverCreateHistoryAndRepeatWithoutWrites()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "CREATE TABLE dbo.Future(Id int);"));
        await new MigrationRunner(TextWriter.Null).RunAsync(db.Options(scripts.Path, status: true));
        var first = await db.Audit(scripts.Path);
        var second = await db.Audit(scripts.Path);
        Assert.True(first.RootElement.GetProperty("DryRun").GetBoolean());
        Assert.False(first.RootElement.GetProperty("WriteModeEnabled").GetBoolean());
        Assert.Equal(first.RootElement.GetProperty("Migrations").GetRawText(), second.RootElement.GetProperty("Migrations").GetRawText());
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables"));
    }

    [Fact]
    public async Task UnprovenMigrationAndZeroChecksumNeverGetMarked()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_unknown", "SELECT 42;"));
        await db.Sql(History + "; INSERT SchemaMigrations VALUES('0001_unknown',REPLICATE('0',64),SYSUTCDATETIME(),0)");
        var before = await db.HistorySnapshot();
        var audit = await db.Audit(scripts.Path);
        Assert.Equal("CHECKSUM_MISMATCH", Find(audit, "0001_unknown").GetProperty("History").GetString());
        Assert.False(Find(audit, "0001_unknown").GetProperty("EligibleForHistoryWrite").GetBoolean());
        Assert.Equal(before, await db.HistorySnapshot());
    }

    [Theory]
    [InlineData("legacy_lookup")]
    [InlineData("wrong_unique")]
    [InlineData("untrusted_fk")]
    [InlineData("disabled_fk")]
    [InlineData("cascade_fk")]
    [InlineData("nullable_creator")]
    public async Task ContractDifferencesFailClosedWithoutRepair(string variant)
    {
        await using var db = await TestDb.Create();
        await db.Sql("""
            CREATE TABLE dbo.Products(ID int NOT NULL PRIMARY KEY);
            CREATE TABLE dbo.Users(ID int NOT NULL PRIMARY KEY);
            CREATE TABLE dbo.Tasks(Id int NOT NULL PRIMARY KEY,ProductId int NOT NULL);
            CREATE TABLE dbo.Support_Tickets(ID int NOT NULL PRIMARY KEY,Product_ID int NOT NULL);
            """);
        if (variant == "legacy_lookup")
            await db.Sql("""
                CREATE TABLE dbo.SupportTicketTaskLinks(Id int IDENTITY NOT NULL PRIMARY KEY,ProductId int NOT NULL,
                    TicketId int NOT NULL,TaskId int NOT NULL,CreatedAt datetime2 NOT NULL,CreatedBy int NOT NULL,
                    IsDeleted bit NOT NULL,DeletedAt datetime2 NULL,DeletedBy int NULL);
                CREATE INDEX IX_SupportTicketTaskLinks_Ticket ON dbo.SupportTicketTaskLinks(ProductId,TicketId,IsDeleted);
                CREATE UNIQUE INDEX UX_SupportTicketTaskLinks_Active ON dbo.SupportTicketTaskLinks(TicketId,TaskId)
                WHERE IsDeleted=0
                """);
        foreach (var batch in MigrationRunner.SplitBatches(File.ReadAllText(Path.Combine(
            Migrations,
            "0031_support_ticket_task_links_contract.sql"))))
            await db.Sql(batch);
        if (variant == "wrong_unique")
            await db.Sql("""
                ALTER TABLE dbo.SupportTicketTaskLinks DROP CONSTRAINT PK_SupportTicketTaskLinks;
                CREATE UNIQUE INDEX WrongUnique ON dbo.SupportTicketTaskLinks(TicketId)
                """);
        if (variant == "untrusted_fk")
            await db.Sql("""
                ALTER TABLE dbo.SupportTicketTaskLinks NOCHECK CONSTRAINT FK_SupportTicketTaskLinks_Task;
                ALTER TABLE dbo.SupportTicketTaskLinks CHECK CONSTRAINT FK_SupportTicketTaskLinks_Task
                """);
        if (variant == "disabled_fk")
            await db.Sql("ALTER TABLE dbo.SupportTicketTaskLinks NOCHECK CONSTRAINT FK_SupportTicketTaskLinks_Task");
        if (variant == "cascade_fk")
            await db.Sql("""
                ALTER TABLE dbo.SupportTicketTaskLinks DROP CONSTRAINT FK_SupportTicketTaskLinks_Task;
                ALTER TABLE dbo.SupportTicketTaskLinks ADD CONSTRAINT FK_SupportTicketTaskLinks_Task FOREIGN KEY(TaskId) REFERENCES dbo.Tasks(Id) ON DELETE CASCADE
                """);
        if (variant == "nullable_creator")
            await db.Sql("ALTER TABLE dbo.SupportTicketTaskLinks ALTER COLUMN CreatedBy int NULL");
        var audit = await db.Audit(Migrations);
        var link = Find(audit, "0031_support_ticket_task_links_contract");
        Assert.Equal("INCOMPATIBLE_OR_MISSING", link.GetProperty("Schema").GetString());
        Assert.False(link.GetProperty("EligibleForHistoryWrite").GetBoolean());
        Assert.NotEmpty(link.GetProperty("Findings").EnumerateArray());
        Assert.Equal(0, await db.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='SchemaMigrations'"));
        if (variant == "legacy_lookup")
            Assert.Equal(3, await db.Scalar("""
                SELECT COUNT(*)
                FROM sys.index_columns
                WHERE object_id=OBJECT_ID('dbo.SupportTicketTaskLinks') AND index_id=INDEXPROPERTY(OBJECT_ID('dbo.SupportTicketTaskLinks'),
                    'IX_SupportTicketTaskLinks_Ticket','IndexID')
                """));
    }

    [Fact]
    public async Task UnknownHistoryAndReadonlyCreateFlagsAreRejected()
    {
        await using var db = await TestDb.Create();
        using var scripts = new Scripts(("0001_first", "SELECT 1;"));
        await db.Sql(History + "; INSERT SchemaMigrations VALUES('0999_unknown',REPLICATE('a',64),SYSUTCDATETIME(),0)");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Run(scripts.Path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MigrationRunner(TextWriter.Null).RunAsync(new()
        {
            ConnectionString = db.ConnectionString,
            MigrationsDirectory = scripts.Path,
            StatusOnly = true,
            CreateDatabase = true
        }));
    }

    [Fact]
    public async Task MissingNativeSandboxBlocksBeforeTestDatabaseCreation()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestDb.Create());
        Assert.Equal("BLOCKED_ENVIRONMENT:NATIVE_EGRESS_SANDBOX_UNAVAILABLE", error.Message);
    }

    private static JsonElement Find(JsonDocument report, string id)
        => report.RootElement.GetProperty("Migrations").EnumerateArray().Single(m => m.GetProperty("MigrationId").GetString() == id);

    private sealed class SignallingWriter : StringWriter
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.StartsWith("apply ") == true)
                Started.TrySetResult();
        }
    }

    private sealed class Scripts : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "TaskRiteSafeScripts_" + Guid.NewGuid().ToString("N"));

        public Scripts(params (string Id, string Sql)[] files)
        {
            Directory.CreateDirectory(Path);
            foreach (var f in files)
                Add(f.Id, f.Sql);
        }

        public void Add(string id, string sql) => File.WriteAllText(System.IO.Path.Combine(Path, id + ".sql"), sql);

        public void Dispose()
        {
            var resolved = System.IO.Path.GetFullPath(Path);
            if (!resolved.StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()))
                || !System.IO.Path.GetFileName(resolved).StartsWith("TaskRiteSafeScripts_"))
                throw new InvalidOperationException();
            Directory.Delete(resolved, true);
        }
    }

    private sealed class TestDb : IAsyncDisposable
    {
        private readonly SqlConnectionStringBuilder target = DockerTestEnvironment.NewDatabaseTarget("SafeRecon");
        public string ConnectionString => target.ConnectionString;

        private void RequireSqlAccess()
        {
            TestIsolationContract.RequireNativeSandbox();
            DockerTestEnvironment.Validate(target.ConnectionString);
        }

        internal static async Task<TestDb> Create()
        {
            TestIsolationContract.RequireNativeSandbox();
            var db = new TestDb();
            DockerTestEnvironment.Validate(db.target.ConnectionString);
            await DockerTestEnvironment.CreateDatabaseAsync(db.target);
            return db;
        }

        private async Task Master(string sql)
        {
            RequireSqlAccess();
            var master = new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "master" };
            await using var c = new SqlConnection(master.ConnectionString);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public MigrationOptions Options(string path, bool status = false, bool audit = false)
            => new() { ConnectionString = ConnectionString, MigrationsDirectory = path, StatusOnly = status, ReconcileDryRun = audit };

        public Task<int> Run(string path)
        {
            RequireSqlAccess();
            return new MigrationRunner(TextWriter.Null).RunAsync(Options(path));
        }

        public async Task Sql(string sql)
        {
            RequireSqlAccess();
            await using var c = new SqlConnection(ConnectionString);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<int> Scalar(string sql)
        {
            RequireSqlAccess();
            await using var c = new SqlConnection(ConnectionString);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }

        public async Task Record(MigrationFile f)
        {
            RequireSqlAccess();
            await using var c = new SqlConnection(ConnectionString);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT SchemaMigrations VALUES(@id,@hash,SYSUTCDATETIME(),0)";
            cmd.Parameters.AddWithValue("@id", f.MigrationId);
            cmd.Parameters.AddWithValue("@hash", f.Checksum);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<string> HistorySnapshot()
        {
            RequireSqlAccess();
            await using var c = new SqlConnection(ConnectionString);
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT MigrationId,Checksum,AppliedAtUtc,DurationMs
                FROM SchemaMigrations
                ORDER BY MigrationId FOR JSON PATH
                """;
            // SQL Server streams long FOR JSON output across rows. Read every chunk
            // so the unchanged exact-history assertions inspect the complete catalog.
            await using var reader = await cmd.ExecuteReaderAsync();
            var json = new StringBuilder();
            while (await reader.ReadAsync())
                json.Append(reader.GetString(0));
            return json.ToString();
        }

        public async Task<JsonDocument> Audit(string path)
        {
            RequireSqlAccess();
            using var w = new StringWriter();
            await new MigrationRunner(w).RunAsync(Options(path, audit: true));
            return JsonDocument.Parse(w.ToString());
        }

        public async ValueTask DisposeAsync()
        {
            RequireSqlAccess();
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }
}
