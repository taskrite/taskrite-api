using System.Collections;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskLookupProjectionTests
{
    private static readonly MethodInfo BuildMethod = typeof(TaskListQueryService).Assembly
        .GetType("TaskRite.Api.Infrastructure.Tasks.TaskLookupProjection", throwOnError: true)!
        .GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static Dictionary<int, List<TValue>> Build<TSource, TValue>(IEnumerable<TSource> rows,
        Func<TSource, int> key, Func<TSource, TValue> project)
        => BuildMethod.MakeGenericMethod(typeof(TSource), typeof(TValue))
            .CreateDelegate<Func<IEnumerable<TSource>, Func<TSource, int>, Func<TSource, TValue>, Dictionary<int, List<TValue>>>>()(rows, key, project);

    [Fact]
    public void PreservesInterleavedKeysRowOrderAndIdentity()
    {
        var rows = new[] { new Row(2, 10, "a"), new Row(1, 11, null), new Row(2, 12, "b"), new Row(0, 13, "") };
        var actual = Build(rows, row => row.TaskId, row => row);
        Assert.Equal(new[] { 2, 1, 0 }, actual.Keys);
        Assert.Equal(new[] { rows[0], rows[2] }, actual[2]);
        Assert.Same(rows[1], actual[1][0]);
        Assert.Null(actual[1][0].Name);
    }

    [Fact]
    public void EnumeratesOnceAndProjectsEveryRowExactlyOnce()
    {
        var enumerations = 0;
        var projections = 0;
        IEnumerable<Row> Rows()
        {
            if (++enumerations != 1)
                throw new InvalidOperationException("Repeated enumeration");
            yield return new(1, 1, "a");
            yield return new(2, 2, "b");
            yield return new(1, 3, "c");
        }
        var result = Build(Rows(), row => row.TaskId, row =>
        {
            projections++;
            return row.Id;
        });
        Assert.Equal(1, enumerations);
        Assert.Equal(3, projections);
        Assert.Equal(new[] { 1, 3 }, result[1]);
    }

    [Fact]
    public void MatchesPreviousProjectionAndSerializedValuesForManyGroups()
    {
        var random = new Random(20261109);
        var rows = Enumerable.Range(0, 10_000).Select(id => new Row(random.Next(0, 1000), id, id % 3 == 0 ? null : $"row-{id}")).ToArray();
        var expected = rows.GroupBy(row => row.TaskId).ToDictionary(group => group.Key,
            group => group.Select(row => new View(row.Id, row.Name, row.Id % 2 == 0)).ToList());
        var actual = Build(rows, row => row.TaskId, row => new View(row.Id, row.Name, row.Id % 2 == 0));
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        Assert.Equal(rows.Length, actual.Values.Sum(group => group.Count));
    }

    [Fact]
    public void EmptyProjectionIsEmptyAndRetainsArgumentValidation()
    {
        Assert.Empty(Build(Array.Empty<Row>(), row => row.TaskId, row => row));
        Assert.Throws<ArgumentNullException>(() => Build<Row, Row>(null!, row => row.TaskId, row => row));
        Assert.Throws<ArgumentNullException>(() => Build<Row, Row>([], null!, row => row));
        Assert.Throws<ArgumentNullException>(() => Build<Row, Row>([], row => row.TaskId, null!));
    }

    [Theory]
    [InlineData("LoadSprintLookupAsync")]
    [InlineData("LoadCommentsLookupAsync")]
    [InlineData("LoadAttachmentsLookupAsync")]
    public async Task EmptyRealLookupDoesNotOpenSqlOrRequireConfiguration(string methodName)
    {
        using var connection = new SqlConnection();
        var method = typeof(TaskListItemComposer).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args = methodName == "LoadSprintLookupAsync"
            ? [connection, Array.Empty<int>(), null, CancellationToken.None, null]
            : [connection, Array.Empty<int>()];
        var task = (Task)method.Invoke(null, args)!;
        await task;
        Assert.Empty((IDictionary)task.GetType().GetProperty("Result")!.GetValue(task)!);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    private sealed record Row(int TaskId, int Id, string? Name);
    private sealed record View(int Id, string? Name, bool IsCurrent);
}
