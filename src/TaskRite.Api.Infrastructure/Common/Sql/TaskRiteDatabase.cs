using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

namespace TaskRite.Api.Infrastructure.Common.Sql;

public enum DatabaseProvider
{
    SqlServer,
    PostgreSql
}

/// <summary>
/// The database this installation runs on: SQL Server, or PostgreSQL with <c>Database:Provider=PostgreSql</c>.
/// Everything that needs a connection asks this type, so no other code names a database driver.
/// </summary>
public sealed record TaskRiteDatabase(DatabaseProvider Provider, string ConnectionString)
{
    public const string ProviderSetting = "Database:Provider";

    public SqlDialect Dialect => SqlDialect.For(Provider);

    public static TaskRiteDatabase From(IConfiguration configuration, string name = "Default")
        => Find(configuration, name) ?? throw new InvalidOperationException($"{name} connection string is not configured.");

    /// <summary>Returns null when the connection string is not configured.</summary>
    public static TaskRiteDatabase? Find(IConfiguration configuration, string name)
    {
        var connectionString = configuration.GetConnectionString(name);
        return string.IsNullOrWhiteSpace(connectionString) ? null : new(ProviderOf(configuration), connectionString);
    }

    public static DatabaseProvider ProviderOf(IConfiguration configuration)
    {
        var value = configuration[ProviderSetting];
        if (string.IsNullOrWhiteSpace(value))
            return DatabaseProvider.SqlServer;
        return Enum.GetNames<DatabaseProvider>().Contains(value, StringComparer.OrdinalIgnoreCase)
            ? Enum.Parse<DatabaseProvider>(value, ignoreCase: true)
            : throw new InvalidOperationException($"{ProviderSetting} must be SqlServer or PostgreSql.");
    }

    public DbConnection CreateConnection() => Provider == DatabaseProvider.PostgreSql
        ? new PostgreSqlConnection(ConnectionString)
        : new SqlConnection(ConnectionString);

    /// <summary>
    /// A connection outside the pool, for locks that belong to the connection: closing it always ends the session,
    /// and it never reconnects silently without the lock.
    /// </summary>
    public DbConnection CreateDedicatedConnection() => Provider == DatabaseProvider.PostgreSql
        ? new PostgreSqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString)
        : new SqlConnection(new SqlConnectionStringBuilder(ConnectionString) { Pooling = false, ConnectRetryCount = 0 }.ConnectionString);
}
