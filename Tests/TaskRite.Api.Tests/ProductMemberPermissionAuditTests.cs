using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.ProductUserManagement.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductMemberPermissionAuditTests
{
    [Fact]
    public async Task Unchanged_permissions_are_not_audited()
        => Assert.Empty(await UpdateAsync(new() { CanManageSprints = true }, new() { CanManageSprints = true }));

    [Fact]
    public async Task First_permission_record_is_audited_with_false_old_values()
    {
        var entry = Assert.Single(await UpdateAsync(null, new()));

        Assert.All(entry.OldValues!.Values, value => Assert.Equal(false, value));
    }

    [Theory]
    [InlineData("canDeleteTasks")]
    [InlineData("canManageSprints")]
    [InlineData("canEditOtherTasks")]
    [InlineData("canAccessDeliveryControl")]
    [InlineData("canAssignSupportTickets")]
    public async Task Each_changed_permission_is_audited(string permission)
    {
        var after = new ProductUserPermissionsDto
        {
            CanDeleteTasks = permission == "canDeleteTasks",
            CanManageSprints = permission == "canManageSprints",
            CanEditOtherTasks = permission == "canEditOtherTasks",
            CanAccessDeliveryControl = permission == "canAccessDeliveryControl",
            CanAssignSupportTickets = permission == "canAssignSupportTickets"
        };

        var entry = Assert.Single(await UpdateAsync(new(), after));

        Assert.Equal(
            new[] { "canDeleteTasks", "canManageSprints", "canEditOtherTasks", "canAccessDeliveryControl", "canAssignSupportTickets" },
            entry.ChangedFields);
        Assert.Equal(permission, Assert.Single(entry.NewValues!, value => Equals(value.Value, true)).Key);
    }

    private static async Task<List<AuditLogEntryRequest>> UpdateAsync(ProductUserPermissionsDto? before, ProductUserPermissionsDto after)
    {
        var entries = new List<AuditLogEntryRequest>();
        var reads = new Queue<ProductUserPermissionsDto?>([before, after]);
        var service = new ProductUserManagementService(
            RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_UserId" ? 5 : true),
            RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true)),
            RemediationProxy.Stub<IProductUserManagementRepository>((name, _) => name switch
            {
                nameof(IProductUserManagementRepository.GetProductUserPermissionsAsync) => Task.FromResult(reads.Dequeue()),
                nameof(IProductUserManagementRepository.GetUserDisplayNameAsync) => Task.FromResult<string?>("Member"),
                _ => Task.FromResult(true)
            }),
            RemediationProxy.Stub<IAuditLogService>((_, args) =>
            {
                entries.Add((AuditLogEntryRequest)args[0]!);
                return Task.CompletedTask;
            }));

        var result = await service.UpdateProductUserPermissionsAsync(new() { ProductId = 1, UserId = 6 });

        Assert.True(result.Succeeded);
        return entries;
    }
}
