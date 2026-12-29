using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Npgsql;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.DatabaseMigrator;

namespace TaskRite.Api.DatabaseTests;

/// <summary>
/// A new database with the full schema for one test run, removed afterwards. The same tests run on SQL Server and on
/// PostgreSQL: TASKRITE_TEST_PROVIDER selects one, TASKRITE_TEST_SERVER is the connection string of an empty test server.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private readonly string _name = "TaskRite_Test_" + Guid.NewGuid().ToString("N")[..12];

    private readonly string _server = Environment.GetEnvironmentVariable("TASKRITE_TEST_SERVER")
        ?? throw new InvalidOperationException("TASKRITE_TEST_SERVER is required. See Tests/TaskRite.Api.DatabaseTests/README.md.");

    public TestDatabase()
    {
        var provider = Environment.GetEnvironmentVariable("TASKRITE_TEST_PROVIDER") ?? nameof(DatabaseProvider.SqlServer);
        var settings = new Dictionary<string, string?> { [TaskRiteDatabase.ProviderSetting] = provider, [InstallationTimeZone.Setting] = "Europe/Istanbul" };
        var parsed = TaskRiteDatabase.ProviderOf(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        settings["ConnectionStrings:Default"] = settings["ConnectionStrings:Dashboard"] = parsed == DatabaseProvider.PostgreSql
            ? new NpgsqlConnectionStringBuilder(_server) { Database = _name, IncludeErrorDetail = true }.ConnectionString
            : new SqlConnectionStringBuilder(_server) { InitialCatalog = _name }.ConnectionString;
        Configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        Database = TaskRiteDatabase.From(Configuration);
        Data = new TestData(Database);
    }

    public IConfiguration Configuration { get; }
    public TaskRiteDatabase Database { get; }
    public TestData Data { get; }
    public bool IsPostgreSql => Database.Provider == DatabaseProvider.PostgreSql;

    public IConfiguration ConfigurationWith(params (string Key, string Value)[] settings) => new ConfigurationBuilder()
        .AddConfiguration(Configuration)
        .AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create<string, string?>(setting.Key, setting.Value)))
        .Build();

    public async Task<DbConnection> OpenAsync()
    {
        var connection = Database.CreateConnection();
        await connection.OpenAsync();
        return connection;
    }

    public async Task InitializeAsync()
    {
        var folders = IsPostgreSql ? new[] { "database", "postgresql", "migrations" } : ["database", "migrations"];
        var options = new MigrationOptions
        {
            ConnectionString = Database.ConnectionString,
            MigrationsDirectory = Path.Combine([AppContext.BaseDirectory, .. folders]),
            CreateDatabase = true
        };
        await using var output = new StringWriter();
        _ = IsPostgreSql
            ? await new PostgreSqlMigrationRunner(output).RunAsync(options)
            : await new MigrationRunner(output).RunAsync(options);
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        await using DbConnection server = IsPostgreSql ? new NpgsqlConnection(_server) : new SqlConnection(_server);
        await server.OpenAsync();
        await using var command = server.CreateCommand();
        command.CommandText = IsPostgreSql
            ? $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)"
            : $"IF DB_ID('{_name}') IS NOT NULL BEGIN ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]; END";
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>All test classes share one database, so every test creates its own users and products.</summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}
