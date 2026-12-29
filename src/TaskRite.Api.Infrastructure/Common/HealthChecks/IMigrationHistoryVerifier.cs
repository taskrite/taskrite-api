using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Common.HealthChecks;

/// <summary>Compares the migration history of a database with the migration files. It only reads.</summary>
public interface IMigrationHistoryVerifier
{
    Task VerifyAsync(TaskRiteDatabase database, string migrationsDirectory, CancellationToken cancellationToken);
}
