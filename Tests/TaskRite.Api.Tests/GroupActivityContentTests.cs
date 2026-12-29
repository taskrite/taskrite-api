using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GroupActivityContentTests
{
    [Theory]
    [InlineData("{\"type\":\"group_activity\",\"activity\":{}}", true)]
    [InlineData("{\"Type\":\"GROUP_ACTIVITY\"}", true)]
    [InlineData("{\"type\":\"code\",\"Type\":\"group_activity\"}", true)]
    [InlineData("hello", false)]
    [InlineData("{\"type\":\"task\",\"task\":{\"taskId\":1}}", false)]
    [InlineData(null, false)]
    public void ClientsCannotSpoofReservedActivityPayloads(string? message, bool reserved)
        => Assert.Equal(reserved, GroupActivityContent.IsReserved(message));
}
