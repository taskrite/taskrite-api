using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductDeletionTests
{
    private readonly List<string> _steps = [];

    [Fact]
    public async Task Deleting_a_product_revokes_its_realtime_access_and_is_audited()
    {
        var result = await Service(stillExists: true).DeleteAsync(10);

        Assert.True(result.Succeeded);
        Assert.Equal(["revoke 10", "delete 10", "audit"], _steps);
    }

    [Fact]
    public async Task A_product_that_someone_else_just_deleted_is_not_found_and_not_audited_again()
    {
        var result = await Service(stillExists: false).DeleteAsync(10);

        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
        Assert.Equal(["revoke 10", "delete 10"], _steps);
    }

    private ProductService Service(bool stillExists)
    {
        var user = RemediationProxy.Stub<ICurrentUserService>((name, _) => name switch
        {
            "get_IsAuthenticated" => true,
            "get_UserId" => 7,
            _ => throw new InvalidOperationException(name)
        });
        var products = RemediationProxy.Stub<IProductRepository>((name, args) =>
        {
            switch (name)
            {
                case nameof(IProductRepository.IsProductManagerAsync):
                    return Task.FromResult(true);
                case nameof(IProductRepository.GetProductAuditSnapshotAsync):
                    return Task.FromResult<ProductAuditSnapshot?>(new() { Id = 10, Name = "Synthetic" });
                case nameof(IProductRepository.DeleteProductAsync):
                    _steps.Add($"delete {args[0]}");
                    return Task.FromResult(stillExists);
                default:
                    throw new InvalidOperationException(name);
            }
        });
        var revoker = RemediationProxy.Stub<IRealtimeMembershipRevoker>((name, args) =>
        {
            Assert.Equal(nameof(IRealtimeMembershipRevoker.RevokeDeletedProductAsync), name);
            _steps.Add($"revoke {args[0]}");
            return ((Func<Task<bool>>)args[1]!)();
        });
        var audit = RemediationProxy.Stub<IAuditLogService>((_, _) =>
        {
            _steps.Add("audit");
            return Task.CompletedTask;
        });
        return new(user, products,
            RemediationProxy.Stub<IProductMemberRepository>((name, _) => throw new InvalidOperationException(name)), audit,
            RemediationProxy.Stub<IBillingService>((name, _) => throw new InvalidOperationException(name)),
            new ConfigurationBuilder().Build(), revoker);
    }
}
