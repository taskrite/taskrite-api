using System.Text.Json;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskUpdatedEventTests
{
    [Fact]
    public void Cleared_fields_are_published_as_cleared()
    {
        var published = Publish(new() { Title = "Task", Description = null!, Priority = null!, Tags = null!, BranchName = "  " });

        foreach (var field in new[] { "storyPoints", "backlogOrder", "branchName", "tags" })
            Assert.Equal(JsonValueKind.Null, published.GetProperty(field).ValueKind);
        Assert.Equal("", published.GetProperty("description").GetString());
        Assert.Equal("medium", published.GetProperty("priority").GetString());
    }

    [Fact]
    public void Kept_fields_are_published_as_they_are_stored()
    {
        var published = Publish(new() { Title = "Task", Tags = ["a"], StoryPoints = 0, BacklogOrder = 4, BranchName = " feature/x " });

        Assert.Equal("[\"a\"]", published.GetProperty("tags").GetString());
        Assert.Equal(0, published.GetProperty("storyPoints").GetInt32());
        Assert.Equal(4, published.GetProperty("backlogOrder").GetInt32());
        Assert.Equal("feature/x", published.GetProperty("branchName").GetString());
    }

    private static JsonElement Publish(UpdateTaskRequest request)
        => JsonSerializer.SerializeToElement(
            TaskUpdatedEvent.Build(1, 20, request, new TaskAssignee(null, null), sprintIds: [], sprintRevision: 0, revision: null),
            JsonSerializerOptions.Web);
}
