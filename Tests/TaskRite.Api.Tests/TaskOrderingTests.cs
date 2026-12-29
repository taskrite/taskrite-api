using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskOrderingTests
{
    private static ReorderTasksRequest Valid() => new() { ProductId = 7, Scope = "board", TaskIds = [3, 1, 2], Offset = 0, MovedTaskId = 1 };

    [Fact]
    public void Validate_AcceptsWellFormedRequest()
    {
        Assert.Null(TaskOrderingService.Validate(Valid()));
        var backlog = Valid();
        backlog.Scope = " Backlog ";
        backlog.Offset = 40;
        Assert.Null(TaskOrderingService.Validate(backlog));
    }

    [Theory]
    [InlineData("product")]
    [InlineData("scope")]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("negative-id")]
    [InlineData("offset")]
    [InlineData("moved-outside")]
    [InlineData("too-many")]
    public void Validate_RejectsMalformedRequest(string mutation)
    {
        var request = Valid();
        switch (mutation)
        {
            case "product":
                request.ProductId = 0;
                break;
            case "scope":
                request.Scope = "sprint";
                break;
            case "empty":
                request.TaskIds = [];
                break;
            case "duplicate":
                request.TaskIds = [1, 1];
                request.MovedTaskId = null;
                break;
            case "negative-id":
                request.TaskIds = [1, -2];
                break;
            case "offset":
                request.Offset = -1;
                break;
            case "moved-outside":
                request.MovedTaskId = 99;
                break;
            case "too-many":
                request.TaskIds = Enumerable.Range(1, TaskOrderingService.MaxTasksPerRequest + 1).ToList();
                request.MovedTaskId = null;
                break;
        }
        Assert.NotNull(TaskOrderingService.Validate(request));
        Assert.NotNull(TaskOrderingService.Validate(null));
    }

    [Fact]
    public void BuildRanks_AreOneBasedPositionsAfterOffset()
    {
        var ranks = TaskOrderingService.BuildRanks(new[] { 30, 10, 20 }, 20);
        Assert.Equal(new[] { 30, 10, 20 }, ranks.Select(r => r.TaskId));
        Assert.Equal(new[] { 21, 22, 23 }, ranks.Select(r => r.Rank));
    }

    [Fact]
    public void Schema_FallsBackToLegacyOrderingUntilMigrationExists()
    {
        if (TaskOrderingSchema.Available)
            return; // Process already probed a live database.
        Assert.Equal(string.Empty, TaskOrderingSchema.Joins());
        Assert.Equal("ISNULL(t.BacklogOrder, 999999)", TaskOrderingSchema.BacklogOrderExpression());
        Assert.Contains("CAST(NULL AS int) AS BoardRank", TaskOrderingSchema.Columns());
    }

    [Fact]
    public async Task Schema_DoesNotRememberAFailedProbeAsAMissingTable()
    {
        if (TaskOrderingSchema.Available)
            return; // Process already probed a live database.
        await using var connection = new UnreachableConnection();
        await Assert.ThrowsAsync<ConnectionLost>(() => TaskOrderingSchema.EnsureAsync(connection));
        await Assert.ThrowsAsync<ConnectionLost>(() => TaskOrderingSchema.EnsureAsync(connection));
    }

    private sealed class ConnectionLost : DbException;

    private sealed class UnreachableConnection : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = "";

        public override string Database => "fixture";
        public override string DataSource => "fixture";
        public override string ServerVersion => "fixture";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new ConnectionLost();
    }
}
