using System.Text.Json;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskAccessPolicyTests
{
    [Theory]
    [InlineData("other", false)]
    [InlineData("", false)]
    [InlineData("unknown-role", false)]
    [InlineData("software-developer", true)]
    [InlineData("frontend-developer", true)]
    [InlineData("cto", true)]
    [InlineData("product-owner", true)]
    [InlineData("project-manager", true)]
    [InlineData("qa-engineer", true)]
    public void KnownDeliveryRolesOnly(string role, bool allowed)
        => Assert.Equal(allowed, TaskAccessPolicy.ScopedReadRoles.Contains(role));

    [Theory]
    [InlineData(0, 7)]
    [InlineData(2, 0)]
    [InlineData(-1, 7)]
    public async Task InvalidIdentityFailsWithoutOpeningDatabase(int product, int user)
    {
        await using var connection = new SqlConnection();
        Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, product, user));
    }

    [Theory]
    [InlineData("{\"type\":\"task\",\"task\":{\"taskId\":7,\"title\":\"SECRET\",\"assignedTo\":\"PRIVATE\",\"priority\":\"high\"}}")]
    [InlineData("{\"Type\":\"TASK\",\"Task\":{\"TaskId\":\"7\",\"Description\":\"SECRET\"},\"extra\":\"PRIVATE\"}")]
    public void TransportStripsAllSnapshotsFromLegacyAndForgedTaskCards(string content)
    {
        var result = TaskShareContent.ReferenceOnly(content)!;
        Assert.DoesNotContain("SECRET", result);
        Assert.DoesNotContain("PRIVATE", result);
        using var parsed = JsonDocument.Parse(result);
        Assert.Equal(7, parsed.RootElement.GetProperty("task").GetProperty("taskId").GetInt32());
        Assert.Equal(2, parsed.RootElement.GetProperty("task").EnumerateObject().Count());
        Assert.Equal(result, TaskShareContent.ReferenceOnly(result));
    }

    [Theory]
    [InlineData("{\"type\":\"task\",\"task\":{\"title\":\"SECRET\"}}")]
    [InlineData("{\"type\":\"task\",\"task\":{\"taskId\":0,\"title\":\"SECRET\"}}")]
    public void InvalidTaskReferencesDoNotCarryMetadata(string content)
        => Assert.Equal("[Task]", TaskShareContent.ReferenceOnly(content));

    [Theory]
    [InlineData("hello")]
    [InlineData("{\"type\":\"code\",\"code\":{\"content\":\"hello\"}}")]
    [InlineData(null)]
    public void OrdinaryChatContentIsPreserved(string? content)
        => Assert.Equal(content, TaskShareContent.ReferenceOnly(content));

    [Theory]
    [InlineData("{\"type\":\"support_ticket\",\"ticket\":{\"id\":71,\"title\":\"Private title\",\"description\":\"Private description\",\"sla\":\"Private SLA\"}}")]
    [InlineData("{\"Type\":\"SUPPORT_TICKET\",\"Ticket\":{\"ID\":\"71\",\"priority\":\"Private priority\"}}")]
    public void TicketTransportCarriesOnlyTheReference(string snapshot)
    {
        var content = TaskShareContent.ReferenceOnly(snapshot)!;
        using var document = JsonDocument.Parse(content);
        Assert.Equal("support_ticket", document.RootElement.GetProperty("type").GetString());
        Assert.Equal(71, document.RootElement.GetProperty("ticket").GetProperty("id").GetInt32());
        Assert.DoesNotContain("Private", content);
        Assert.Equal(content, TaskShareContent.ReferenceOnly(content));
    }

    [Fact]
    public void InvalidTicketReferenceDropsTheSnapshot() => Assert.Equal("[Ticket]",
        TaskShareContent.ReferenceOnly("{\"type\":\"support_ticket\",\"ticket\":{\"id\":0,\"title\":\"Private\"}}"));
}
