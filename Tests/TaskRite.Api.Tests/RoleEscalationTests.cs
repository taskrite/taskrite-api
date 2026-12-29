using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserManagement.Models;
using Xunit;

namespace TaskRite.Api.Tests;

// Offline only: fake repository, fake current user, fake HttpMessageHandler. No Program/SQL/SMTP/worker starts.
public sealed class RoleEscalationTests
{
    [Theory]
    [InlineData("CTO", "Software Developer", "CTO", true)]
    [InlineData("CTO", "CTO", "Software Developer", true)]
    [InlineData("Product Owner", "Software Developer", "CTO", false)]
    [InlineData("Project Manager", "Software Developer", "CTO", false)]
    [InlineData("Project Manager", "Software Developer", "Product Owner", false)]
    [InlineData("Project Manager", "Software Developer", "Software Developer", true)]
    [InlineData("Product Owner", "CTO", "Software Developer", false)]
    [InlineData("Software Developer", "Software Developer", "CTO", false)]
    public void Role_assignment_never_grants_a_higher_authority(string actor, string current, string next, bool allowed)
        => Assert.Equal(allowed, ProductRoleAssignmentPolicy.CanAssign(1, 2, actor, current, next));

    [Theory]
    [InlineData("Product Owner")]
    [InlineData("Project Manager")]
    [InlineData("CTO")]
    public void Self_promotion_is_denied(string role) => Assert.False(ProductRoleAssignmentPolicy.CanAssign(1, 1, role, role, "CTO"));

    [Theory]
    [InlineData("Project Manager")]
    [InlineData("Product Owner")]
    public void Invitation_cannot_grant_CTO_or_reinvite_self_as_CTO(string actor)
    {
        Assert.False(ProductRoleAssignmentPolicy.CanInvite(1, null, actor, null, "CTO"));
        Assert.False(ProductRoleAssignmentPolicy.CanInvite(1, 1, actor, actor, "CTO"));
        Assert.True(ProductRoleAssignmentPolicy.CanInvite(1, null, actor, null, "Software Developer"));
    }

    [Theory]
    [InlineData("list")]
    [InlineData("update")]
    [InlineData("reset")]
    public async Task Product_CTO_and_new_product_owner_without_explicit_grant_cannot_manage_instance_users(string action)
    {
        var repository = RemediationProxy.Stub<IUserManagementRepository>((name, args) => name == "CanManageInstanceUsersAsync"
            ? Task.FromResult(false)
            : throw new Exception("Unauthorized data access: " + name));
        var service = UserService(repository, DeploymentMode.Enterprise);
        var error = action switch
        {
            "list" => (await service.GetUsersAsync()).ErrorType,
            "update" => (await service.UpdateUserAsync(99, new() { Mail = "fixture@example.invalid", Name = "Test", Surname = "User" })).ErrorType,
            _ => (await service.ResetPasswordAsync(99)).ErrorType
        };
        Assert.Equal(OperationErrorType.Forbidden, error);
    }

    [Fact]
    public async Task Explicit_grant_is_fresh_and_SaaS_never_uses_Enterprise_global_permission()
    {
        var allowed = true;
        var repository = RemediationProxy.Stub<IUserManagementRepository>((name, args) => name switch
        {
            "CanManageInstanceUsersAsync" => Task.FromResult(allowed),
            "GetUsersAsync" => Task.FromResult<IReadOnlyCollection<UserManagementListItemDto>>([new() { Id = 2 }]),
            _ => throw new Exception(name)
        });
        var service = UserService(repository, DeploymentMode.Enterprise);
        Assert.True((await service.GetUsersAsync()).Succeeded);
        allowed = false;
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetUsersAsync()).ErrorType);
        allowed = true;
        Assert.Equal(OperationErrorType.Forbidden, (await UserService(repository, DeploymentMode.SaaS).GetUsersAsync()).ErrorType);
    }

    private static UserManagementService UserService(IUserManagementRepository repo, DeploymentMode mode)
        => new(
            Actor(),
            RemediationProxy.Stub<IEntitlementService>((n, _) => n == "get_Mode" ? mode : throw new Exception(n)),
            repo,
            RemediationProxy.Stub<IUserManagementEmailSender>((_, _) => throw new Exception("No SMTP allowed")));

    private static ICurrentUserService Actor()
        => RemediationProxy.Stub<ICurrentUserService>((n, _) => n == "get_UserId" ? 5 : n == "get_IsAuthenticated" ? true : throw new Exception(n));
}
