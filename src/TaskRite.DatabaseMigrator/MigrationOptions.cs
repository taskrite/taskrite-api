namespace TaskRite.DatabaseMigrator;

public sealed class MigrationOptions
{
    public required string ConnectionString { get; init; }
    public required string MigrationsDirectory { get; init; }
    public bool CreateDatabase { get; init; }
    public bool ReconcileDryRun { get; init; }
    public bool StatusOnly { get; init; }
}

public sealed record MigrationCliArguments(string Command, string? Connection, string? Migrations, bool CreateDatabase)
{
    public static MigrationCliArguments Parse(string[] args)
    {
        var command = "status";
        string? connection = null, migrations = null;
        var create = false;
        var dry = false;
        var i = 0;
        if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            command = args[i++].ToLowerInvariant();
        if (command is not ("status" or "migrate" or "reconcile"))
            throw new ArgumentException("Expected status, migrate or reconcile.");
        for (; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--connection":
                    connection = Value();
                    break;
                case "--migrations":
                    migrations = Value();
                    break;
                case "--create-database":
                    create = true;
                    break;
                case "--dry-run":
                    dry = true;
                    break;
                default:
                    throw new ArgumentException("Unknown or disabled management option. Reconciliation writes are disabled.");
            }
        }
        if (create && command != "migrate")
            throw new ArgumentException("Read-only modes cannot create databases.");
        if (dry && command == "migrate")
            throw new ArgumentException("--dry-run cannot be used with migrate; use status or reconcile.");
        return new(command, connection, migrations, create);
        string Value()
        {
            if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Option value is required.");
            return args[i];
        }
    }
}
