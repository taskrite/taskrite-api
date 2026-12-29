using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class WorkspaceProductDirectoryTests
{
    private static ProductService Service(IProductRepository repository, bool authenticated = true)
    {
        var user = RemediationProxy.Stub<ICurrentUserService>((name, _) => name switch
{
    "get_IsAuthenticated" => authenticated,
    "get_UserId" => 7,
    _ => throw new InvalidOperationException(name)
});
        return new(user, repository,
            RemediationProxy.Stub<IProductMemberRepository>((name, _) => throw new InvalidOperationException(name)),
            RemediationProxy.Stub<IAuditLogService>((name, _) => throw new InvalidOperationException(name)),
            RemediationProxy.Stub<IBillingService>((name, _) => throw new InvalidOperationException(name)),
            new ConfigurationBuilder().Build(),
            RemediationProxy.Stub<IRealtimeMembershipRevoker>((name, _) => throw new InvalidOperationException(name)));
    }

    [Fact]
    public async Task Foreign_workspace_is_denied_before_listing_products()
    {
        var repository = RemediationProxy.Stub<IProductRepository>((name, args) =>
        {
            Assert.Equal("HasAccountAccessAsync", name);
            Assert.Equal(22, args[0]);
            Assert.Equal(7, args[1]);
            return Task.FromResult(false);
        });
        var result = await Service(repository).GetProductsAsync(accountId: 22);
        Assert.False(result.Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_workspace_is_rejected_without_querying_any_products(int accountId)
    {
        var repository = RemediationProxy.Stub<IProductRepository>((name, _) => throw new InvalidOperationException(name));
        Assert.False((await Service(repository).GetProductsAsync(accountId: accountId)).Succeeded);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(22)]
    public async Task Authorized_workspace_is_forwarded_to_the_paged_repository_query(int accountId)
    {
        var calls = new List<string>();
        var repository = RemediationProxy.Stub<IProductRepository>((name, args) =>
        {
            calls.Add(name);
            if (name == "HasAccountAccessAsync")
            {
                Assert.Equal(accountId, args[0]);
                return Task.FromResult(true);
            }
            Assert.Equal("GetProductsAsync", name);
            Assert.Equal(7, args[0]);
            Assert.Equal(2, args[1]);
            Assert.Equal(10, args[2]);
            Assert.Equal(accountId, args[7]);
            return Task.FromResult<(IReadOnlyCollection<ProductSummaryDto>, int)>((new[] { new ProductSummaryDto { id = accountId } }, 1));
        });
        var result = await Service(repository).GetProductsAsync(page: 2, pageSize: 10, accountId: accountId);
        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "HasAccountAccessAsync", "GetProductsAsync" }, calls);
    }

    [Fact]
    public async Task Switcher_can_still_discover_all_authorized_memberships_without_an_account_filter()
    {
        var repository = RemediationProxy.Stub<IProductRepository>((name, args) =>
        {
            Assert.Equal("GetProductsAsync", name);
            Assert.Null(args[7]);
            return Task.FromResult<(IReadOnlyCollection<ProductSummaryDto>, int)>((Array.Empty<ProductSummaryDto>(), 0));
        });
        Assert.True((await Service(repository).GetProductsAsync()).Succeeded);
    }

    [Fact]
    public async Task Unauthenticated_requests_are_denied_before_workspace_or_product_queries()
    {
        var repository = RemediationProxy.Stub<IProductRepository>((name, _) => throw new InvalidOperationException(name));
        Assert.False((await Service(repository, false).GetProductsAsync(accountId: 11)).Succeeded);
    }
}
