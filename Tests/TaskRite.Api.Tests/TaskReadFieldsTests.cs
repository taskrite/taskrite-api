using System.Text.Json;
using TaskRite.Api.Application.Tasks.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskReadFieldsTests
{
    [Fact]
    public void Status_and_label_reach_the_response_under_the_names_the_client_reads()
    {
        var response = new TaskDetailResponseDto();

        new TaskDetailSqlDto { Status = "review", StatusLabel = "In Review" }.CopyReadFieldsTo(response);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, JsonSerializerOptions.Web));
        Assert.Equal("review", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("In Review", json.RootElement.GetProperty("statusLabel").GetString());
    }

    [Fact]
    public void Every_task_read_model_carries_the_status()
    {
        Type[] models = [typeof(TaskDetailResponseDto), typeof(TaskDetailResponseReturnDto), typeof(TaskSummaryDto), typeof(TaskDetailSqlDto), typeof(TaskListRawDto)];

        Assert.All(models, model => Assert.True(typeof(TaskReadFieldsDto).IsAssignableFrom(model), model.Name));
    }
}
