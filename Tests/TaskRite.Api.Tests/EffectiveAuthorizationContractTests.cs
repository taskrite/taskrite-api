using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class EffectiveAuthorizationContractTests
{
    [Theory]
    [InlineData(typeof(TaskEffectivePermissionsController))]
    [InlineData(typeof(InteractiveTicketPermissionsController))]
    [InlineData(typeof(GitLabIntegrationsController))]
    public void NewReadContractsAreAuthenticatedAndNeverAcceptUserIdAuthority(Type type)
    {
        Assert.NotNull(type.GetCustomAttribute<AuthorizeAttribute>());
        var methods = type.GetMethods().Where(m => m.Name is "GetTaskPermissions" or "GetProductPermissions" or "GetPermissions" or "GetEffectiveConfigs").ToArray();
        Assert.NotEmpty(methods);
        foreach (var method in methods)
            Assert.DoesNotContain(method.GetParameters(), p => string.Equals(p.Name, "userId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TaskAndTicketContractsVersionScopeAndSeparateDestructiveRights()
    {
        var task = new TaskEffectivePermissionsDto(1, 4, 10, 7, true, true, true, false, false);
        var ticket = new InteractiveTicketPermissionsDto(1, 3, 10, 7, true, true, true, false, false);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(task, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(4, json.RootElement.GetProperty("taskId").GetInt32());
        Assert.False(json.RootElement.GetProperty("canManageSprints").GetBoolean());
        Assert.False(task.CanDelete);
        Assert.True(ticket.CanReply);
        Assert.False(ticket.CanAssign);
        Assert.False(ticket.CanDelete);
    }
}
