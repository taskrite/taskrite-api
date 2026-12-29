namespace TaskRite.DatabaseMigrator;

public sealed record MigrationFile(string MigrationId, string Path, string Sql, string Checksum);
