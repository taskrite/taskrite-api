using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskSearchTests
{
    [Theory]
    [InlineData("100%", "%100~%%")]
    [InlineData("a_b", "%a~_b%")]
    [InlineData("[abc]", "%~[abc]%")]
    [InlineData("a~b", "%a~~b%")]
    [InlineData("O'Brien", "%O'Brien%")]
    public void Search_treats_wildcards_as_literal_user_text(string term, string pattern)
        => Assert.Equal(pattern, TaskSearchPattern.LiteralContains(term));

    [Theory]
    [InlineData(1, "valid", 0, OperationErrorType.Unauthorized)]
    [InlineData(1, "x", 7, OperationErrorType.Validation)]
    [InlineData(0, "valid", 7, OperationErrorType.Validation)]
    public async Task Invalid_search_is_rejected_without_database_access(int product, string query, int user, OperationErrorType error)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["ConnectionStrings:Default"] = "not-a-real-sql-connection" }).Build();
        var service = new TaskListQueryService(config, NullLogger<TaskListQueryService>.Instance);
        var result = await service.SearchTasksAsync(product, query, 8, user);
        Assert.False(result.Succeeded);
        Assert.Equal(error, result.ErrorType);
    }
}
