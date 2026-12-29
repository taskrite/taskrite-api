using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatAuthorizationSurfaceTests
{
    [Theory]
    [InlineData("system_admin", false)]
    [InlineData("user", true)]
    public async Task Numeric_system_admin_collision_cannot_reach_product_repository_but_normal_user_is_preserved(string role, bool allowed)
    {
        var checks = 0;
        var reads = 0;
        var access = RemediationProxy.Stub<IProductAccessService>((name, args) =>
        {
            Assert.Equal("HasAccessAsync", name);
            checks++;
            Assert.Equal(10, args[0]);
            Assert.Equal(7, args[1]);
            return Task.FromResult(true);
        });
        var query = RemediationProxy.Stub<IChatQueryRepository>((name, args) =>
        {
            if (name == "GetConversationsForUserAsync")
            {
                reads++;
                return Task.FromResult<IReadOnlyList<ChatConversationListRow>>([]);
            }
            if (name == "GetMembersForGroupsAsync")
                return Task.FromResult<IReadOnlyDictionary<int, IReadOnlyList<ChatGroupMemberRow>>>(new Dictionary<int, IReadOnlyList<ChatGroupMemberRow>>());
            throw new InvalidOperationException(name);
        });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "never-opened-synthetic" }).Build();
        var service = ChatControllerTestHost.Create(
            [new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, role)],
            conversations: new ChatConversationService(config, null!, access, null!, query));
        var result = await service.GetGroups(10);
        if (allowed)
        {
            Assert.IsType<OkObjectResult>(result);
            Assert.Equal(1, checks);
            Assert.Equal(1, reads);
        }
        else
        {
            Assert.IsType<UnauthorizedResult>(result);
            Assert.Equal(0, checks);
            Assert.Equal(0, reads);
        }
    }

    [Fact]
    public async Task SharedItemsReauthorizesResourcesAndConversationBeforeReturningMetadata()
    {
        var canReadTicket = true;
        var revokeAfterProjection = false;
        var membershipChecks = 0;
        var date = new DateTime(2026, 11, 1);
        var query = RemediationProxy.Stub<IChatQueryRepository>((method, args) =>
        {
            Assert.Equal("GetConversationSharedItemsAsync", method);
            Assert.Equal(11, args[0]);
            return Task.FromResult(new ChatSharedItemsProjection(
                [new(12, 8, "Unassigned task metadata", "high", null, "open", "Owner", "todo", date, null, null, 2)],
                [new(71, "Authorized ticket", "Description", "open", "high", "Finance", "IT", "author", "", date, null, date, null, null, 3),
                 new(72, "Restricted ticket", "Restricted description", "open", "high", "Finance", "IT", "author", "", date, null, date, null, null, 4)]));
        });
        var work = RemediationProxy.Stub<IWorkItemAccessService>((method, args) =>
        {
            Assert.Equal(7, args[1]);
            return method switch
            {
                "CanAccessChatGroupAsync" => Task.FromResult(++membershipChecks == 1 || !revokeAfterProjection),
                "CanAccessSupportTicketAsync" => Task.FromResult(canReadTicket && (int)args[0]! == 71),
                "CanAccessTaskAsync" => Task.FromResult(false),
                _ => throw new InvalidOperationException(method)
            };
        });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "never-opened-synthetic" }).Build();
        var service = ChatControllerTestHost.Create(
            [new Claim(ClaimTypes.NameIdentifier, "7")],
            conversations: new ChatConversationService(config, null!, null!, work, query));
        var allowed = Assert.IsType<OkObjectResult>(await service.GetConversationSharedItems(11));
        var json = JsonSerializer.Serialize(allowed.Value);
        Assert.Contains("Authorized ticket", json);
        Assert.DoesNotContain("Restricted", json);
        Assert.DoesNotContain("Unassigned task metadata", json);
        canReadTicket = false;
        var denied = Assert.IsType<OkObjectResult>(await service.GetConversationSharedItems(11));
        Assert.DoesNotContain("Authorized ticket", JsonSerializer.Serialize(denied.Value));
        revokeAfterProjection = true;
        membershipChecks = 0;
        Assert.IsType<ForbidResult>(await service.GetConversationSharedItems(11));
    }
}
