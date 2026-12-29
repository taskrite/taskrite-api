using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskFieldChangesTests
{
    private static OldTaskSnapshotDto Current() => new()
    {
        Title = "Login",
        Description = "Text",
        ProductColumnId = 1,
        ColumnLabel = "To do",
        NewColumnLabel = "To do",
        Priority = "medium",
        Assignee = "Ada",
        DueDate = new DateTime(2026, 3, 9),
        Tags = "[\"api\"]",
        StoryPoints = 3,
        BacklogOrder = 5,
        BranchName = "feature/login"
    };

    private static UpdateTaskRequest SameAsCurrent() => new()
    {
        Title = "Login",
        Description = "Text",
        ProductColumnId = 1,
        Priority = "medium",
        Assignee = "Ada",
        DueDate = "2026-03-09",
        Tags = ["api"],
        StoryPoints = 3,
        BacklogOrder = 5,
        BranchName = "feature/login"
    };

    [Fact]
    public void Same_values_give_no_changes()
        => Assert.Empty(TaskFieldChanges.Between(Current(), SameAsCurrent()));

    [Fact]
    public void Every_changed_field_is_listed_in_a_fixed_order_with_old_and_new_value()
    {
        var current = Current();
        current.NewColumnLabel = "Done";
        var request = new UpdateTaskRequest
        {
            Title = "Sign in",
            Description = "New text",
            ProductColumnId = 2,
            Priority = "high",
            Assignee = "Grace",
            DueDate = null,
            Tags = [],
            StoryPoints = null,
            BacklogOrder = 6,
            BranchName = " feature/sign-in "
        };

        Assert.Equal(
            [
                new("Title", "Login", "Sign in"),
                new("Description", "Text", "New text"),
                new("ProductColumn", "To do", "Done"),
                new("Priority", "medium", "high"),
                new("Assignee", "Ada", "Grace"),
                new("DueDate", "2026-03-09", null),
                new("Tags", "[\"api\"]", "[]"),
                new("StoryPoints", "3", null),
                new("BacklogOrder", "5", "6"),
                new("BranchName", "feature/login", "feature/sign-in"),
            ],
            TaskFieldChanges.Between(current, request));
    }

    [Fact]
    public void Moving_between_columns_with_the_same_label_is_still_a_change()
    {
        var request = SameAsCurrent();
        request.ProductColumnId = 2;
        Assert.Equal(new TaskFieldChange("ProductColumn", "To do", "To do"), Assert.Single(TaskFieldChanges.Between(Current(), request)));
    }

    [Fact]
    public void Missing_priority_counts_as_medium_and_blanks_around_a_branch_are_ignored()
    {
        var request = SameAsCurrent();
        request.Priority = null!;
        request.BranchName = "  feature/login ";
        Assert.Empty(TaskFieldChanges.Between(Current(), request));
    }

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(null, null, "  ", false)]
    [InlineData(null, null, "Ada", true)]
    [InlineData(4, null, null, true)]
    [InlineData(null, 7, null, true)]
    public void An_assignee_is_set_by_any_id_or_a_name(int? principalId, int? userId, string? name, bool expected)
        => Assert.Equal(expected, new AssigneeSelection(principalId, userId, name).IsSet);

    [Theory]
    [InlineData("USER", 7)]
    [InlineData("user", 7)]
    [InlineData("AGENT", null)]
    public void Only_a_user_fills_the_older_assignee_id(string principalType, int? expected)
        => Assert.Equal(expected, new TaskAssignee(4, new AssigneePrincipal { ID = 4, PrincipalType = principalType, UserId = 7 }).LegacyUserId);
}
