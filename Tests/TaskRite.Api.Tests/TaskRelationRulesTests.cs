using TaskRite.Api.Application.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskRelationRulesTests
{
    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, -3)]
    [InlineData(5, 5)]
    public void Rejects_missing_or_self_relations(int taskId, int relatedTaskId)
        => Assert.NotNull(TaskRelationRules.ValidatePair(taskId, relatedTaskId));

    [Fact]
    public void Accepts_another_task() => Assert.Null(TaskRelationRules.ValidatePair(5, 9));

    [Fact]
    public void Stores_each_pair_once_whichever_side_adds_it()
    {
        Assert.Equal((5, 9), TaskRelationRules.OrderPair(5, 9));
        Assert.Equal((5, 9), TaskRelationRules.OrderPair(9, 5));
    }

    [Fact]
    public void Migration_keeps_relations_symmetric_and_separate_from_dependencies()
    {
        var root = AppContext.BaseDirectory;
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "database", "migrations", "0071_task_relations.sql");
            if (!File.Exists(path))
                continue;
            var sql = File.ReadAllText(path);
            Assert.Contains("CHECK (LowTaskId < HighTaskId)", sql);
            Assert.Contains("UNIQUE (LowTaskId, HighTaskId)", sql);
            Assert.DoesNotContain("TaskDependencies (", sql);
            return;
        }
        Assert.Fail("0071_task_relations.sql was not found above the test output directory.");
    }
}
