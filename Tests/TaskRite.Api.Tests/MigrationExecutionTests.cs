using TaskRite.DatabaseMigrator;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MigrationExecutionTests
{
    [Theory]
    [InlineData("0037_microsoft365_support_mail")]
    [InlineData("0038_microsoft365_shared_mailboxes")]
    [InlineData("0042_support_inbox_productivity")]
    public void ReviewedExecutionRepairsKeepSourceChecksumAndRejectModifiedSource(string id)
    {
        var root = FindRoot();
        var file = MigrationDiscovery.Discover(Path.Combine(root, "database/migrations")).Single(x => x.MigrationId == id);
        var plan = MigrationExecution.Resolve(file);
        Assert.Equal(file.Checksum, plan.SourceChecksum);
        Assert.NotEqual(plan.SourceChecksum, plan.ExecutionChecksum);
        Assert.Equal(plan.ExecutionChecksum, MigrationExecution.Hash(plan.Sql));
        var altered = file with { Sql = file.Sql + "\n-- changed" };
        Assert.Throws<InvalidOperationException>(() => MigrationExecution.Resolve(altered));
        Assert.Throws<InvalidOperationException>(() => MigrationExecution.Resolve(altered with { Checksum = MigrationExecution.Hash(altered.Sql) }));
    }

    [Fact]
    public void UnrepairedMigrationsExecuteExactlyTheirSource()
    {
        var file = new MigrationFile("0099_test", "unused", "SELECT 1;", MigrationExecution.Hash("SELECT 1;"));
        var plan = MigrationExecution.Resolve(file);
        Assert.Equal(file.Sql, plan.Sql);
        Assert.Equal(file.Checksum, plan.ExecutionChecksum);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaskRite.Api.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Source root unavailable");
    }
}
