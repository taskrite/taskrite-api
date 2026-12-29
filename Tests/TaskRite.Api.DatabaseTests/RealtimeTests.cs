using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Calls;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class RealtimeTests(TestDatabase test)
{
    private readonly ChatServices _chat = new(test.Configuration);

    [Fact]
    public async Task Realtime_groups_are_open_only_to_their_members()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var (product, member, outsider) = (scene.Product, scene.Member.UserId, await test.Data.UserAsync());
        await using var services = new ServiceCollection().AddSingleton<IWorkItemAccessService>(_chat.WorkItems).BuildServiceProvider();
        var groups = new RealtimeGroupAuthorization(test.Configuration, services.GetRequiredService<IServiceScopeFactory>());

        foreach (var name in new[] { $"product_{product.Id}", $"group_{scene.GroupId}" })
        {
            Assert.Equal(product.Id, (await groups.AuthorizeAsync(name, member, default))?.ProductId);
            Assert.Null(await groups.AuthorizeAsync(name, outsider, default));
        }
        Assert.NotNull(await groups.AuthorizeAsync($"calls:{product.AccountId}:{product.Id}:{member}", member, default));
        Assert.Null(await groups.AuthorizeAsync($"calls:{product.AccountId + 1000000}:{product.Id}:{member}", member, default));
        Assert.True(await groups.CanReceiveAsync("TaskUpdated", new(product.Id), member, default));
        Assert.False(await groups.CanReceiveAsync("TaskUpdated", new(product.Id), outsider, default));

        var taskId = await test.Data.TaskAsync(product);
        foreach (var (module, entity) in new[] { ("chat", scene.GroupId), ("tasks", taskId) })
        {
            var scope = new RealtimeGroupScope(product.Id, null, new(product.Id, 1, module, entity));
            Assert.True(await groups.CanReceiveAsync("CdnFileUploaded", scope, member, default));
            Assert.False(await groups.CanReceiveAsync("CdnFileUploaded", scope, outsider, default));
        }
    }

    [Fact]
    public async Task Only_one_instance_holds_the_realtime_lease()
    {
        var configuration = test.ConfigurationWith(("Deployment:Mode", "SaaS"));
        await using var first = new RealtimeSingleInstanceLease(configuration);
        await using var second = new RealtimeSingleInstanceLease(configuration);
        await first.StartAsync(default);
        await first.EnsureAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.StartAsync(default));
        await first.StopAsync(default);
        await second.StartAsync(default);
        await second.EnsureAsync(default);
    }

    [Fact]
    public async Task Call_members_are_read_for_people_of_the_conversation()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        await test.Data.ExecuteAsync(
            "INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @UserId, 'member')",
            new { scene.Product.AccountId, scene.Member.UserId });
        var access = new CallAccess(test.Configuration, _chat.WorkItems);
        var call = await access.ReadAsync(scene.GroupId, scene.Product.Id, scene.Product.AccountId, scene.Member.UserId, default);
        Assert.True(call.IsGroup);
        Assert.Equal(
            [(scene.Owner.UserId, "Ada Lovelace"), (scene.Member.UserId, "Ada Lovelace")],
            call.Members.OrderBy(member => member.UserId).Select(member => (member.UserId, member.Name)));
        await Assert.ThrowsAsync<HubException>(async () => await access.ReadAsync(scene.GroupId, scene.Product.Id, scene.Product.AccountId, await test.Data.UserAsync(), default));
    }
}
