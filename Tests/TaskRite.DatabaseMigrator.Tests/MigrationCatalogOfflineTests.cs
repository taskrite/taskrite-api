using Xunit;

namespace TaskRite.DatabaseMigrator.Tests;

// File IO only; no fixture, service provider, connection or environment configuration.
public sealed class MigrationCatalogOfflineTests
{
    [Fact]
    public void ImmutableMigrationCatalogMatchesReviewedIdsOrderAndChecksums()
    {
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../database/migrations"));
        var reviewed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "migration-catalog.sha256"));
        Assert.NotEmpty(reviewed);
        Assert.Equal(reviewed.Length, reviewed.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(reviewed, MigrationDiscovery.Discover(directory).Select(m => m.MigrationId + ":" + m.Checksum).ToArray());
    }

    [Fact]
    public void AllSourceAndExecutionPlansMatchReviewedManifestWithoutDatabaseAccess()
    {
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../database/migrations"));
        var reviewed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "migration-execution-catalog.sha256"));
        var files = MigrationDiscovery.Discover(directory);
        Assert.Equal(files.Count, reviewed.Length);
        Assert.Equal(reviewed.Length, reviewed.Select(x => x.Split(':')[0]).Distinct(StringComparer.Ordinal).Count());
        var actual = files.Select(file =>
        {
            var plan = MigrationExecution.Resolve(file);
            Assert.Equal(file.Checksum, plan.SourceChecksum);
            Assert.Equal(MigrationExecution.Hash(plan.Sql), plan.ExecutionChecksum);
            return file.MigrationId + ":" + plan.SourceChecksum + ":" + plan.ExecutionChecksum + ":1";
        }).ToArray();
        Assert.Equal(reviewed, actual);
    }
}
