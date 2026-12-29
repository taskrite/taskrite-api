using TaskRite.Api.Application.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SprintCompletionRulesTests
{
    [Theory]
    [InlineData("keep", null, true)]
    [InlineData("keep", 9, false)]
    [InlineData("backlog", null, true)]
    [InlineData("backlog", 9, false)]
    [InlineData("sprint", 9, true)]
    [InlineData("sprint", null, false)]
    [InlineData("sprint", 0, false)]
    [InlineData("sprint", 5, false)]
    [InlineData("delete", null, false)]
    [InlineData("", null, false)]
    public void Target_is_given_only_when_tasks_move_to_another_sprint(string disposition, int? target, bool valid) =>
        Assert.Equal(valid, SprintCompletionRules.IsWellFormed(5, new() { UnfinishedDisposition = disposition, TargetSprintId = target }));

    [Theory]
    [InlineData(null, true)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", true)]
    [InlineData("", true)]
    [InlineData("a b", false)]
    [InlineData("ş", false)]
    public void Idempotency_key_is_ascii_letters_digits_and_dashes(string? key, bool valid) =>
        Assert.Equal(valid, SprintCompletionRules.IsWellFormed(5, new() { IdempotencyKey = key }));

    [Fact]
    public void Limits_are_inclusive()
    {
        Assert.True(SprintCompletionRules.IsWellFormed(5, new() { IdempotencyKey = new string('a', 100), ExpectedSprintRevision = 0 }));
        Assert.False(SprintCompletionRules.IsWellFormed(5, new() { IdempotencyKey = new string('a', 101) }));
        Assert.False(SprintCompletionRules.IsWellFormed(5, new() { ExpectedSprintRevision = -1 }));
    }

    [Fact]
    public void Only_the_original_empty_request_works_without_revisions()
    {
        Assert.False(SprintCompletionRules.RequiresRevisions(new()));
        Assert.True(SprintCompletionRules.RequiresRevisions(new() { UnfinishedDisposition = "backlog" }));
        Assert.True(SprintCompletionRules.RequiresRevisions(new() { IdempotencyKey = "k" }));
        Assert.True(SprintCompletionRules.RequiresRevisions(new() { ExpectedSprintRevision = 1 }));
        Assert.True(SprintCompletionRules.HasRevisions(new() { ExpectedSprintRevision = 1, IdempotencyKey = "k", ExpectedTaskRevisions = [] }));
        Assert.False(SprintCompletionRules.HasRevisions(new() { ExpectedSprintRevision = 1, IdempotencyKey = " ", ExpectedTaskRevisions = [] }));
        Assert.False(SprintCompletionRules.HasRevisions(new() { ExpectedSprintRevision = 1, IdempotencyKey = "k" }));
    }
}
