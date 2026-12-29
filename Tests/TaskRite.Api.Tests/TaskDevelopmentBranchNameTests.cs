using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskDevelopmentBranchNameTests
{
    [Theory]
    [InlineData("Ödeme ekranı: şifre / çıkış", "42-odeme-ekrani-sifre-cikis")]
    [InlineData("  API_v2 -- fix!  ", "42-api_v2-fix")]
    [InlineData("???", "42")]
    [InlineData(null, "task-42")]
    public void Suggested_name_is_built_from_the_id_and_an_ascii_title(string? title, string expected) =>
        Assert.Equal(expected, TaskDevelopmentService.BuildTaskBranchName(42, title));
}
