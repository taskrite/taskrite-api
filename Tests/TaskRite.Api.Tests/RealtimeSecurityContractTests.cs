using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RealtimeSecurityContractTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void GeneralHub_SeparatesChatGroupAndProductGroupJoins()
    {
        var hub = ReadSource("Hubs", "GeneralHub.cs");

        Assert.Contains("JoinProductGroup(int productId)", hub, StringComparison.Ordinal);
        Assert.Contains("SignalRGroupNames.Product(productId)", hub, StringComparison.Ordinal);
        Assert.Contains("throw new HubException(\"You do not have access to this product.\")", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("HasProductAccessAsync(groupId)", hub, StringComparison.Ordinal);
    }

    private static string ReadSource(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }
}
