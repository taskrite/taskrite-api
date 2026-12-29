using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Infrastructure.Billing;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class AccountScopeSelectionTests
{
    [Theory]
    [InlineData("invalid")]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Invalid_header_is_rejected_before_database_access(string header)
    {
        var context = AuthenticatedContext();
        context.Request.Path = "/api/billing/current";
        context.Request.Headers["X-TaskRite-Account-Id"] = header;
        var nextCalled = false;
        var middleware = new AccountScopeMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context, new ConfigurationBuilder().Build());
        Assert.Equal(400, context.Response.StatusCode);
        Assert.False(nextCalled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("12")]
    public async Task Enterprise_shared_entitlements_remain_available_without_saas_account_selection(string? installationAccount)
    {
        var context = AuthenticatedContext();
        context.Request.Path = "/api/account-entitlements/current";
        context.Request.Headers["X-TaskRite-Account-Id"] = installationAccount;
        var nextCalled = false;
        var middleware = new AccountScopeMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context, new ConfigurationBuilder().Build());
        Assert.True(nextCalled);
        Assert.False(context.Items.ContainsKey(AccountScopeSelection.ItemKey));
    }

    [Fact]
    public async Task Saas_never_assigns_an_installation_account()
    {
        var saas = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = "SaaS" }).Build();
        using var adoption = new InstallationAccountAdoption(saas, NullLogger<InstallationAccountAdoption>.Instance, TimeProvider.System);
        await adoption.StartAsync(default);
        // Without a connection string the step would keep retrying if it touched the database.
        await adoption.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static DefaultHttpContext AuthenticatedContext()
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test"));
        return context;
    }

    [Fact]
    public void Multiple_accounts_require_explicit_selection_and_unknown_account_is_denied()
    {
        Assert.Null(AccountScopeSelection.Select(new[] { 10, 20 }, null));
        Assert.Equal(20, AccountScopeSelection.Select(new[] { 10, 20 }, 20));
        Assert.Null(AccountScopeSelection.Select(new[] { 10, 20 }, 30));
        Assert.Equal(10, AccountScopeSelection.Select(new[] { 10 }, null));
        Assert.Null(AccountScopeSelection.Select(Array.Empty<int>(), null));
    }
}
