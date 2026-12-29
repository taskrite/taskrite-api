using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskBatchPermissionTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(10, 1)]
    [InlineData(50, 1)]
    [InlineData(257, 2)]
    [InlineData(3000, 12)]
    public async Task Real_dapper_path_has_bounded_command_and_parameter_counts(int count, int commands)
    {
        using var db = new RecordingConnection();
        var ids = Enumerable.Range(1, count).ToArray();
        var actual = await TaskAccessPolicy.GetReadableTaskIdsAsync(db, 10, 7, ids);
        Assert.Equal(ids, actual.Order());
        Assert.Equal(commands, db.Calls.Count);
        Assert.All(db.Calls, call =>
        {
            Assert.InRange(call.Parameters.Count, 1, 300);
            Assert.Equal(10, call.Parameters["ProductId"]);
            Assert.Equal(7, call.Parameters["UserId"]);
            Assert.Contains("t.IsDeleted = 0 OR t.IsDeleted IS NULL", call.Sql);
            Assert.Contains("t.ProductId = @ProductId", call.Sql);
            Assert.Contains("p.Status = 1", call.Sql);
            Assert.Contains("ISNULL(pu.Status, 1) = 1", call.Sql);
            Assert.Contains("pr.IsActive = 1", call.Sql);
        });
    }

    [Fact]
    public async Task Duplicates_and_invalid_ids_are_normalized_before_parameter_expansion()
    {
        using var db = new RecordingConnection();
        var actual = await TaskAccessPolicy.GetReadableTaskIdsAsync(db, 10, 7, [0, -1, 1, 1, 2, int.MinValue]);
        Assert.Equal(new[] { 1, 2 }, actual.Order());
        Assert.Single(db.Calls);
        Assert.Equal(2, db.Calls[0].Parameters.Keys.Count(x => x.StartsWith("TaskIds")));
        using var invalid = new RecordingConnection();
        Assert.Empty(await TaskAccessPolicy.GetReadableTaskIdsAsync(invalid, 0, 7, [1]));
        Assert.Empty(await TaskAccessPolicy.GetReadableTaskIdsAsync(invalid, 10, 0, [1]));
        Assert.Empty(invalid.Calls);
    }

    [Fact]
    public async Task Single_and_batch_use_identical_task_and_membership_sql_without_decision_cache()
    {
        using var db = new RecordingConnection();
        Assert.Contains(1, await TaskAccessPolicy.GetReadableTaskIdsAsync(db, null, 7, [1]));
        Assert.Contains(1, await TaskAccessPolicy.GetReadableTaskIdsAsync(db, 10, 7, [1]));
        Assert.Equal(db.Calls[0].Sql, db.Calls[1].Sql);
        db.Allowed = false;
        Assert.Empty(await TaskAccessPolicy.GetReadableTaskIdsAsync(db, 10, 7, [1]));
        Assert.Equal(3, db.Calls.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public async Task Ticket_detail_uses_one_set_check_and_preserves_candidate_order_and_partial_filter(int count)
    {
        var ids = Enumerable.Range(1, count).Reverse().ToArray();
        var checks = 0;
        var revoked = false;
        var work = RemediationProxy.Stub<IWorkItemAccessService>((name, args) =>
        {
            Assert.Equal("GetReadableTaskIdsAsync", name);
            checks++;
            Assert.Equal(10, args[0]);
            Assert.Equal(7, args[1]);
            Assert.Equal(ids, (IEnumerable<int>)args[2]!);
            return Task.FromResult<IReadOnlySet<int>>(revoked ? new HashSet<int>() : ids.Where(i => i % 2 == 1).ToHashSet());
        });
        var repo = RemediationProxy.Stub<ISupportTicketDetailRepository>((name, _) => name switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new() { id = 99, title = "Ticket", createdAt = DateTime.UtcNow, priority = "medium" }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>(ids.Select(i => new LinkedTaskDto { Id = i, Title = "Task " + i }).ToArray()),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(new Dictionary<string, SupportTicketSlaPolicy>()),
            _ => throw new InvalidOperationException(name)
        });
        var current = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated"
            ? true
            : name == "get_UserId" ? 7 : throw new InvalidOperationException(name));
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var service = new SupportTicketDetailService(current, product, repo, work);
        var result = await service.GetDetailAsync(10, 99);
        Assert.Equal(ids.Where(i => i % 2 == 1), result.Value!.LinkedTasks.Select(t => t.Id));
        Assert.Equal(count == 0 ? 0 : 1, checks);
        revoked = true;
        var next = await service.GetDetailAsync(10, 99);
        Assert.Empty(next.Value!.LinkedTasks);
    }

    // Records actual Dapper command construction; deliberately not a SQL engine or a policy simulator.
    private sealed class RecordingConnection : DbConnection
    {
        public readonly List<(string Sql, Dictionary<string, object?> Parameters)> Calls = [];
        public bool Allowed = true;

        [AllowNull]
        public override string ConnectionString { get; set; } = "";

        public override string Database => "fixture";
        public override string DataSource => "fixture";
        public override string ServerVersion => "fixture";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string value) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel level) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new RecordingCommand(this);

        private sealed class RecordingCommand(RecordingConnection owner) : DbCommand
        {
            private readonly SqlCommand _parameters = new();

            [AllowNull]
            public override string CommandText { get; set; } = "";

            public override int CommandTimeout { get; set; }
            public override CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection? DbConnection { get; set; } = owner;
            protected override DbTransaction? DbTransaction { get; set; }
            protected override DbParameterCollection DbParameterCollection => _parameters.Parameters;
            public override void Cancel() { }
            public override int ExecuteNonQuery() => throw new NotSupportedException();
            public override object? ExecuteScalar() => throw new NotSupportedException();
            public override void Prepare() { }
            protected override DbParameter CreateDbParameter() => new SqlParameter();

            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
            {
                var parameters = Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName.TrimStart('@'), p => p.Value);
                owner.Calls.Add((CommandText, parameters));
                var table = new DataTable();
                table.Columns.Add("Id", typeof(int));
                if (owner.Allowed)
                    foreach (var p in parameters.Where(x => x.Key.StartsWith("TaskIds")))
                        table.Rows.Add(p.Value);
                return table.CreateDataReader();
            }

            protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken ct) => Task.FromResult(ExecuteDbDataReader(behavior));

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    _parameters.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
