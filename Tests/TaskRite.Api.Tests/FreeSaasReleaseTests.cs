using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Infrastructure.Licensing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class FreeSaasReleaseTests
{
    public static IEnumerable<object[]> DeferredPaths() => new[]
    {
        "/api/checkout/cart", "/api/checkout/cart/items", "/api/checkout/quote", "/api/checkout/orders",
        "/api/billing/profiles", "/api/billing/profiles/123/default", "/api/billing/payment-providers",
        "/api/billing/change-plan", "/api/billing/payment-callback", "/API/CHECKOUT/orders/"
    }.Select(path => new object[] { path });

    [Theory]
    [MemberData(nameof(DeferredPaths))]
    public async Task SaaS_rejects_deferred_routes_before_account_database_or_action_execution(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Method = "POST";
        context.Response.Body = new MemoryStream();
        var middleware = new FreeSaasReleaseMiddleware(_ => throw new InvalidOperationException("Downstream must not run"));
        await middleware.InvokeAsync(context, Entitlements(DeploymentMode.SaaS));
        Assert.Equal(404, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/tasks")]
    [InlineData("/api/tasks/search")]
    [InlineData("/api/tasks/sprints")]
    [InlineData("/api/chat")]
    [InlineData("/api/calendar")]
    [InlineData("/api/gitlab")]
    [InlineData("/api/timeentries")]
    [InlineData("/api/support-tickets")]
    [InlineData("/api/dashboard")]
    [InlineData("/api/delivery-control")]
    [InlineData("/api/billing/current")]
    [InlineData("/generalHub")]
    public async Task Active_surfaces_pass_to_existing_authorization(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        var called = false;
        await new FreeSaasReleaseMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        })
            .InvokeAsync(context, Entitlements(DeploymentMode.SaaS));
        Assert.True(called);
    }

    [Theory]
    [MemberData(nameof(DeferredPaths))]
    public async Task Enterprise_routes_keep_existing_authorization(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        var called = false;
        await new FreeSaasReleaseMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        })
            .InvokeAsync(context, Entitlements(DeploymentMode.Enterprise));
        Assert.True(called);
    }

    public static IEnumerable<object[]> CheckoutOperations() => typeof(ICheckoutService).GetMethods().Select(method => new object[] { method.Name });

    [Theory]
    [MemberData(nameof(CheckoutOperations))]
    public async Task Every_checkout_service_entry_point_denies_SaaS_without_repository_side_effects(string operation)
    {
        var user = User();
        var repository = RemediationProxy.Stub<ICheckoutRepository>((name, _) => throw new InvalidOperationException("Unexpected checkout data access: " + name));
        var tax = RemediationProxy.Stub<ITaxIdentifierProtectionService>((name, _) => throw new InvalidOperationException(name));
        var service = new CheckoutService(user, repository, tax, new ConfigurationBuilder().Build(), Entitlements(DeploymentMode.SaaS));
        var method = typeof(ICheckoutService).GetMethod(operation)!;
        var args = method.GetParameters().Select(parameter => parameter.ParameterType.IsValueType
            ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
        var task = (Task)method.Invoke(service, args)!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        Assert.Equal(false, result.GetType().GetProperty("Succeeded")!.GetValue(result));
        Assert.Equal(OperationErrorType.Forbidden, result.GetType().GetProperty("ErrorType")!.GetValue(result));
    }

    [Fact]
    public async Task Paid_activation_and_even_enabled_legacy_callback_cannot_bypass_Free_release()
    {
        var repo = RemediationProxy.Stub<IBillingRepository>((name, _) => throw new InvalidOperationException("Must not activate/read billing: " + name));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Deployment:Mode"] = "SaaS",
            ["Billing:LegacyPaymentCallback:Enabled"] = "true",
            ["Billing:PaymentCallbackSecret"] = "synthetic-test-secret"
        }).Build();
        var service = new BillingService(User(), Entitlements(DeploymentMode.SaaS), repo, config);
        var change = await service.ChangeCurrentPlanAsync(new ChangePlanRequestDto { PlanCode = "premium" });
        var callback = await service.CompletePaymentCallbackAsync(new BillingPaymentCallbackRequestDto
        { Secret = "synthetic-test-secret", Status = "paid", AccountId = 10, PlanCode = "premium" });
        Assert.Equal(OperationErrorType.Forbidden, change.ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, callback.ErrorType);
    }

    [Theory]
    [InlineData("Checkout")]
    [InlineData("Paid_Subscription")]

    public void Configured_features_cannot_enable_a_deferred_SaaS_capability(string feature)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SaaS:EnabledFeatures:0"] = feature }).Build();
        var service = new SaasEntitlementService(config);
        Assert.False(service.HasFeature(feature));
        Assert.False(service.CheckFeature(feature).IsAllowed);
        Assert.DoesNotContain(feature, service.GetFeatures());
    }

    private static ICurrentUserService User()
        => RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_UserId" ? 7 : name == "get_IsAuthenticated" ? true : throw new InvalidOperationException(name));

    private static IEntitlementService Entitlements(DeploymentMode mode) => RemediationProxy.Stub<IEntitlementService>((name, _) => name switch
    {
        "get_Mode" => mode,
        "get_IsEntitlementAvailable" => true,
        "HasFeature" => true,
        _ => throw new InvalidOperationException(name)
    });
}
