using TaskRite.Api.Application.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskSavedViewRulesTests
{
    [Theory]
    [InlineData("board", "board")]
    [InlineData(" Backlog ", "backlog")]
    [InlineData("calendar", null)]
    [InlineData(null, null)]
    public void Accepts_only_the_two_pages(string? scope, string? expected)
        => Assert.Equal(expected, TaskSavedViewRules.NormalizeScope(scope));

    [Fact]
    public void Keeps_only_the_board_keys_sorted_and_drops_everything_else()
        => Assert.Equal("blocked=1&priority=high&view=list",
            TaskSavedViewRules.NormalizeQuery("board", "?view=list&taskId=42&priority=high&blocked=1&token=abc"));

    [Fact]
    public void First_value_wins_and_empty_or_odd_values_are_dropped()
        => Assert.Equal("priority=high",
            TaskSavedViewRules.NormalizeQuery("board", "priority=high&priority=low&status=&column=1%3B2&epic=<x>"));

    [Fact]
    public void Backlog_search_text_is_kept_encoded()
        => Assert.Equal("q=login%20%C3%A7%C3%B6z&readiness=ready",
            TaskSavedViewRules.NormalizeQuery("backlog", "q=login+%C3%A7%C3%B6z&readiness=ready&q=other"));

    [Fact]
    public void Board_does_not_store_free_text()
        => Assert.Equal(string.Empty, TaskSavedViewRules.NormalizeQuery("board", "q=secret&status=in%20progress"));

    [Fact]
    public void Malformed_escapes_are_skipped_not_fatal()
        => Assert.Equal("sort=priority", TaskSavedViewRules.NormalizeQuery("backlog", "q=%E0%A4%A&sort=priority"));

    [Fact]
    public void An_empty_query_is_a_valid_default_view()
        => Assert.Equal(string.Empty, TaskSavedViewRules.NormalizeQuery("backlog", null));

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Benim hatalarım", true)]
    public void Names_must_not_be_blank(string name, bool valid)
        => Assert.Equal(valid, TaskSavedViewRules.ValidateName(name) is null);

    [Fact]
    public void Names_are_capped()
    {
        Assert.Null(TaskSavedViewRules.ValidateName(new string('a', TaskSavedViewRules.MaxNameLength)));
        Assert.NotNull(TaskSavedViewRules.ValidateName(new string('a', TaskSavedViewRules.MaxNameLength + 1)));
    }
}
