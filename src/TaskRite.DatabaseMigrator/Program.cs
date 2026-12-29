using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Npgsql;
using TaskRite.DatabaseMigrator;

MigrationCliArguments cli;
try
{
    cli = MigrationCliArguments.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
var command = cli.Command;

var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var connectionString = cli.Connection
    ?? configuration.GetConnectionString("Default")
    ?? configuration.GetConnectionString("Dashboard");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Connection string is required. Provide --connection or ConnectionStrings:Default.");
    return 2;
}

// The API reads the same setting, see TaskRiteDatabase.
var provider = configuration["Database:Provider"];
var usesPostgreSql = string.Equals(provider, "PostgreSql", StringComparison.OrdinalIgnoreCase);
if (!usesPostgreSql && !string.IsNullOrWhiteSpace(provider) && !provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Database:Provider must be SqlServer or PostgreSql.");
    return 2;
}

var migrationsDirectory = cli.Migrations
    ?? ResolveDefaultMigrationsDirectory(usesPostgreSql ? Path.Combine("database", "postgresql", "migrations") : Path.Combine("database", "migrations"));

try
{
    var options = new MigrationOptions
    {
        ConnectionString = connectionString,
        MigrationsDirectory = migrationsDirectory,
        CreateDatabase = cli.CreateDatabase,
        StatusOnly = command.Equals("status", StringComparison.OrdinalIgnoreCase),
        ReconcileDryRun = command.Equals("reconcile", StringComparison.OrdinalIgnoreCase)
    };
    return usesPostgreSql
        ? await new PostgreSqlMigrationRunner(Console.Out).RunAsync(options)
        : await new MigrationRunner(Console.Out).RunAsync(options);
}
catch (PostgresException error)
{
    Console.Error.WriteLine($"PostgreSQL error {error.SqlState}: {error.MessageText}");
    return 1;
}
catch (SqlException error)
{
    Console.Error.WriteLine($"SQL Server error {error.Number}: {error.Message}");
    return 1;
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error)
{
    // Other messages, such as those about a malformed connection string, can repeat a part of the password.
    Console.Error.WriteLine(error.GetType().Name);
    return 1;
}

static string ResolveDefaultMigrationsDirectory(string relativePath)
{
    var outputPath = Path.Combine(AppContext.BaseDirectory, relativePath);
    if (Directory.Exists(outputPath))
        return outputPath;

    var sourcePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath));
    return Directory.Exists(sourcePath)
        ? sourcePath
        : Path.Combine(Directory.GetCurrentDirectory(), relativePath);
}
