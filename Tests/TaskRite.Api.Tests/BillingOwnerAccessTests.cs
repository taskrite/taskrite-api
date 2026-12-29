using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class BillingOwnerAccessTests
{
    private static ICurrentUserService User(bool authenticated = true) => RemediationProxy.Stub<ICurrentUserService>((name, _) => name switch
{
    "get_IsAuthenticated" => authenticated,
    "get_UserId" => 7,
    _ => throw new InvalidOperationException(name)
});

    private static IEntitlementService Entitlements(DeploymentMode mode)
        => RemediationProxy.Stub<IEntitlementService>((name, _) => name == "get_Mode" ? mode : throw new InvalidOperationException(name));

    private static BillingService Service(IBillingRepository repository, DeploymentMode mode = DeploymentMode.SaaS, bool authenticated = true)
        => new(User(authenticated), Entitlements(mode), repository, new ConfigurationBuilder().Build());

    [Theory]
    [InlineData(DeploymentMode.SaaS)]
    [InlineData(DeploymentMode.Enterprise)]
    public async Task Non_owner_cannot_read_billing_in_any_deployment(DeploymentMode mode)
    {
        var repository = RemediationProxy.Stub<IBillingRepository>((name, args) => name switch
        {
            "GetAccountIdForUserAsync" => Task.FromResult<int?>(22),
            "IsAccountBillingAdminAsync" => Task.FromResult(false),
            _ => throw new InvalidOperationException("Private data must not be queried: " + name)
        });
        var result = await Service(repository, mode).GetCurrentAsync();
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Owner_receives_only_the_selected_workspaces_billing()
    {
        var repository = RemediationProxy.Stub<IBillingRepository>((name, args) =>
        {
            if (name == "GetAccountIdForUserAsync")
                return Task.FromResult<int?>(11);
            if (name == "IsAccountBillingAdminAsync")
            {
                Assert.Equal(11, args[0]);
                Assert.Equal(7, args[1]);
                return Task.FromResult(true);
            }
            Assert.Equal("GetCurrentOverviewAsync", name);
            Assert.Equal(7, args[0]);
            return Task.FromResult<BillingOverviewDto?>(new() { AccountId = 11, PriceMonthlyDecimal = 50 });
        });
        var result = await Service(repository).GetCurrentAsync();
        Assert.True(result.Succeeded);
        Assert.Equal(11, result.Value!.AccountId);
    }

    [Fact]
    public async Task Owning_one_workspace_does_not_authorize_billing_of_another()
    {
        var repository = RemediationProxy.Stub<IBillingRepository>((name, args) =>
        {
            if (name == "GetAccountIdForUserAsync")
                return Task.FromResult<int?>(22);
            Assert.Equal("IsAccountBillingAdminAsync", name);
            Assert.Equal(22, args[0]);
            return Task.FromResult((int)args[0]! == 11);
        });
        Assert.Equal(OperationErrorType.Forbidden, (await Service(repository).GetCurrentAsync()).ErrorType);
    }

    [Fact]
    public async Task Unauthenticated_request_never_queries_billing()
    {
        var repository = RemediationProxy.Stub<IBillingRepository>((name, _) => throw new InvalidOperationException(name));
        Assert.Equal(OperationErrorType.Unauthorized, (await Service(repository, authenticated: false).GetCurrentAsync()).ErrorType);
    }

    [Fact]
    public async Task Shared_entitlements_omit_all_financial_fields()
    {
        var overview = new BillingOverviewDto
        {
            AccountId = 11,
            DeploymentType = "SaaS",
            Currency = "USD",
            PriceMonthlyDecimal = 999,
            PlanName = "Private plan",
            PaymentHistory = new[] { new BillingPaymentHistoryDto { InvoiceId = "private-invoice" } },
            Features = new[] { new BillingFeatureDto { FeatureKey = "task-management", IsEnabled = true } },
            Usage = new[] { new BillingUsageDto { MetricKey = "MaxProducts", UsedValue = 1, LimitValue = 5 } }
        };
        var repository = RemediationProxy.Stub<IBillingRepository>((name, _) =>
        {
            Assert.Equal("GetCurrentEntitlementsAsync", name);
            return Task.FromResult<BillingOverviewDto?>(overview);
        });
        var controller = new AccountEntitlementsController(Service(repository));
        var result = Assert.IsType<OkObjectResult>(await controller.GetCurrent(CancellationToken.None));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(new[] { "accountId", "deploymentType", "features", "usage" }, json.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
        Assert.Single(json.RootElement.GetProperty("features").EnumerateArray());
        Assert.DoesNotContain("private-invoice", json.RootElement.GetRawText());
        Assert.DoesNotContain("Private plan", json.RootElement.GetRawText());
    }

    [Fact]
    public async Task Entitlements_keep_bare_unauthorized_and_not_found_answers()
    {
        var repository = RemediationProxy.Stub<IBillingRepository>((name, _) => name == "GetCurrentEntitlementsAsync"
            ? Task.FromResult<BillingOverviewDto?>(null)
            : throw new InvalidOperationException(name));
        Assert.IsType<UnauthorizedResult>(await new AccountEntitlementsController(Service(repository, authenticated: false)).GetCurrent(CancellationToken.None));
        Assert.IsType<NotFoundResult>(await new AccountEntitlementsController(Service(repository)).GetCurrent(CancellationToken.None));
    }

    [Fact]
    public async Task Non_owner_cannot_read_checkout_cart_or_billing_profiles()
    {
        var repository = RemediationProxy.Stub<ICheckoutRepository>((name, _) => name switch
        {
            "GetAccountIdForUserAsync" => Task.FromResult<int?>(22),
            "GetAccountBillingCurrencyAsync" => Task.FromResult("TRY"),
            "IsAccountBillingAdminAsync" => Task.FromResult(false),
            _ => throw new InvalidOperationException("Private billing must not be queried: " + name)
        });
        var tax = RemediationProxy.Stub<ITaxIdentifierProtectionService>((name, _) => throw new InvalidOperationException(name));
        var service = new CheckoutService(User(), repository, tax);
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetCartAsync()).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetBillingProfilesAsync()).ErrorType);
    }
}
