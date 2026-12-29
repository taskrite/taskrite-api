using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.TestIsolation;

namespace TaskRite.Api.IntegrationTests;

public sealed class SqlServerIntegrationFixture
{
    public const string ConnectionStringEnvironmentVariable = "TASKRITE_INTEGRATION_TEST_CONNECTION";

    public SqlServerIntegrationFixture() : this(Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
        ?? throw new InvalidOperationException($"{ConnectionStringEnvironmentVariable} is required for isolated SQL integration tests."))
    { }

    internal static SqlServerIntegrationFixture ForOwnedDocker(string connectionString)
    {
        DockerTestEnvironment.Validate(connectionString);
        using var c = new SqlConnection(connectionString);
        c.Open();
        DockerTestEnvironment.VerifyActualAsync(c).GetAwaiter().GetResult();
        return new SqlServerIntegrationFixture(connectionString);
    }

    internal static SqlServerIntegrationFixture ForOwnedCatalog(string connectionString)
        => new(DockerTestEnvironment.AdmitLegacyTarget(connectionString));

    private SqlServerIntegrationFixture(string connectionString)
    {
        // Native test startup must be isolated BEFORE parsing or opening SQL.
        TestIsolationContract.RequireNativeSandbox();
        DockerTestEnvironment.Validate(connectionString);
        ConnectionString = connectionString;
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        var catalog = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(catalog))
        {
            throw new InvalidOperationException("The integration test connection string must specify Initial Catalog.");
        }

        var normalizedCatalog = catalog.Trim();
        var lowerCatalog = normalizedCatalog.ToLowerInvariant();
        var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TaskRite_Legacy",
            "master",
            "model",
            "msdb",
            "tempdb"
        };

        if (forbidden.Contains(normalizedCatalog) ||
            (!lowerCatalog.Contains("test") && !lowerCatalog.Contains("_it") && !lowerCatalog.Contains("integration")))
        {
            throw new InvalidOperationException(
                $"Refusing to run SQL integration tests against database '{normalizedCatalog}'. " +
                "The database name must contain 'test', '_it', or 'integration' and must not be a known dev/prod/system database.");
        }

        Configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = ConnectionString
            })
            .Build();
    }

    public string ConnectionString { get; }

    public IConfiguration Configuration { get; }

    public async Task<SqlConnection> OpenConnectionAsync()
    {
        TestIsolationContract.RequireNativeSandbox();
        DockerTestEnvironment.Validate(ConnectionString);
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await DockerTestEnvironment.VerifyActualAsync(connection);
        return connection;
    }

    public async Task AssertSafeSchemaAsync()
    {
        await using var connection = await OpenConnectionAsync();
        var databaseName = await connection.ExecuteScalarAsync<string>("SELECT DB_NAME();");
        if (!string.Equals(
            databaseName,
            new SqlConnectionStringBuilder(ConnectionString).InitialCatalog,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Connected to unexpected database '{databaseName}'.");
        }

        var missing = (await connection.QueryAsync<string>(@"
            SELECT v.Name
            FROM (VALUES
                ('dbo.Users'),
                ('dbo.User_Profiles'),
                ('dbo.Products'),
                ('dbo.Product_Users'),
                ('dbo.ProductRoles'),
                ('dbo.Product_User_Permissions'),
                ('dbo.ChatGroups'),
                ('dbo.ChatGroupMembers'),
                ('dbo.ChatMessages')
            ) AS v(Name)
            WHERE OBJECT_ID(v.Name, 'U') IS NULL"))
            .ToArray();

        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                "The integration test database is missing required TaskRite tables: " + string.Join(", ", missing));
        }
    }
}
