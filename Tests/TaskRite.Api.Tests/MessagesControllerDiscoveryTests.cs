using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MessagesControllerDiscoveryTests
{
    private static ServiceProvider MvcServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var listener = new DiagnosticListener("OfflineMessagesDiscovery");
        services.AddSingleton(listener);
        services.AddSingleton<DiagnosticSource>(listener);
        var mvc = services.AddControllers();
        mvc.PartManager.ApplicationParts.Clear();
        mvc.PartManager.FeatureProviders.Clear();
        mvc.PartManager.FeatureProviders.Add(new MessagesOnly());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void MvcDiscoversOnlyTheFiveHttpActionsAndNeverBindsTheFilterAsAnEndpoint()
    {
        using var services = MvcServices();
        var actions = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
        Assert.Equal(
            new[] { "DeleteMessage", "GetUnreadCount", "GetUserMessages", "MarkAllAsRead", "MarkAsRead" },
            actions.Select(a => a.MethodInfo.Name).OrderBy(n => n).ToArray());
        Assert.All(actions, a => Assert.Equal(typeof(MessagesController), a.ControllerTypeInfo.AsType()));
        Assert.All(actions, a => Assert.DoesNotContain(a.Parameters, p => p.ParameterType == typeof(ActionExecutionDelegate) || p.ParameterType == typeof(ActionExecutingContext)));
    }

    [Theory]
    [InlineData("system_admin", false)]
    [InlineData("user", true)]
    public async Task MvcControllerFilterStillEnforcesTheNotificationIdentityRealm(string role, bool allowed)
    {
        using var services = MvcServices();
        var descriptor = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .First(a => a.MethodInfo.Name == "GetUnreadCount");
        var filter = Assert.Single(descriptor.FilterDescriptors.Where(f => f.Filter.GetType().Name == "ControllerActionFilter"));
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, role) }, "fixture"));
        var action = new ActionContext(http, new RouteData(), descriptor);
        var controller = new MessagesController(null!);
        var context = new ActionExecutingContext(action, [], new Dictionary<string, object?>(), controller);
        var called = false;
        await ((IAsyncActionFilter)filter.Filter).OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult(new ActionExecutedContext(action, [], controller));
        });
        Assert.Equal(allowed, called);
        if (!allowed)
            Assert.IsType<ForbidResult>(context.Result);
    }

    private sealed class MessagesOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature) => feature.Controllers.Add(typeof(MessagesController).GetTypeInfo());
    }
}
