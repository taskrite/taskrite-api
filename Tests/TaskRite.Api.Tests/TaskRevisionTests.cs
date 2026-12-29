using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskRevisionTests
{
    [Theory]
    [InlineData(null, 428)]
    [InlineData("invalid", 400)]
    [InlineData("0x0000000000000002", 409)]
    public async Task ExpectedRevisionDenialsHappenBeforeAnySqlMutation(string? expected, int status)
    {
        await using var connection = new SqlConnection(); // deliberately unopened
        var error = await Assert.ThrowsAsync<TaskConcurrencyException>(() =>
            TaskConcurrency.ArmExpectedAsync(connection, null!, 1, expected, new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }));
        Assert.Equal(status, error.Status);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task LegacyModeDoesNotInventCasAndRejectsSuppliedRevision(string? flag)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [TaskConcurrency.Flag] = flag }).Build();
        await using var connection = new SqlConnection();
        Assert.False(TaskConcurrency.Enabled(config));
        await TaskConcurrency.ArmAsync(config, connection, null!, 1, 7, null);
        var error = await Assert.ThrowsAsync<TaskConcurrencyException>(() =>
            TaskConcurrency.ArmAsync(config, connection, null!, 1, 7, "0x0000000000000001"));
        Assert.Equal(503, error.Status);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void InvalidFlagFailsClosedAndPartialWritersCannotClaimGlobalCoverage()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [TaskConcurrency.Flag] = "invalid" }).Build();
        Assert.Equal(503, Assert.Throws<TaskConcurrencyException>(() => TaskConcurrency.Enabled(config)).Status);
        Assert.Contains(TaskWriterCoverage.Entries, entry => entry.Id == "git.branch" && entry.State == "Partial");
        Assert.False(TaskConcurrency.AllWritersAdopted);
    }
}
