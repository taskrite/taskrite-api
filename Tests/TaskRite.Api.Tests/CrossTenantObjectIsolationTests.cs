using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CrossTenantObjectIsolationTests
{
    [Fact]
    public void CreateResponse_ForeignTicket_AuthorizesBeforeSideEffects()
    {
        var service = ReadSource("src", "TaskRite.Api.Application", "SupportTickets", "SupportTicketResponseService.cs");
        var addMethod = service
            .Split("public async Task<OperationResult<AddTicketResponseResult>> AddAsync", StringSplitOptions.None)[1]
            .Split("public async Task<OperationResult> DeleteAsync", StringSplitOptions.None)[0];

        AssertOrder(addMethod, "_productAccess.HasAccessAsync", "_repository.CanAccessTicketAsync");
        AssertOrder(addMethod, "_repository.CanAccessTicketAsync", "_repository.AddResponseAsync");
        AssertOrder(addMethod, "_repository.CanAccessTicketAsync", "NotifyTicketChangedAsync");
    }

    private static void AssertOrder(string text, string earlier, string later)
    {
        var earlierIndex = text.IndexOf(earlier, StringComparison.Ordinal);
        var laterIndex = text.IndexOf(later, StringComparison.Ordinal);

        Assert.True(earlierIndex >= 0, $"Missing expected text: {earlier}");
        Assert.True(laterIndex >= 0, $"Missing expected text: {later}");
        Assert.True(earlierIndex < laterIndex, $"Expected '{earlier}' before '{later}'.");
    }

    private static string ReadSource(params string[] segments)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(segments).ToArray()));
    }
}
