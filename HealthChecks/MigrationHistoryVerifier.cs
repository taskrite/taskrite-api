using TaskRite.Api.Infrastructure.Common.HealthChecks;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.DatabaseMigrator;

namespace TaskRite.Api.HealthChecks;

public sealed class MigrationHistoryVerifier : IMigrationHistoryVerifier
{
    public Task VerifyAsync(TaskRiteDatabase database, string migrationsDirectory, CancellationToken cancellationToken)
        => database.Provider == DatabaseProvider.PostgreSql
            ? PostgreSqlMigrationRunner.VerifyAsync(database.ConnectionString, migrationsDirectory, cancellationToken)
            : MigrationRunner.VerifyAsync(database.ConnectionString, migrationsDirectory, cancellationToken);
}
