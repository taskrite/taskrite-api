using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.ProductUserManagement.Models;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Application.UserProfiles.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using TaskRite.Api.Infrastructure.UserManagement;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.DatabaseTests;

/// <summary>Members' roles and permissions, the user administration of an installation and the own profile.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class UserTests(TestDatabase test)
{
    private const string Developer = "Software Developer";

    private readonly ProductUserManagementRepository _members = new(test.Configuration);
    private readonly UserManagementRepository _users = new(test.Configuration);

    [Fact]
    public async Task Role_changes_only_from_the_role_the_actor_has_seen()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        Assert.True(await _members.CanManageProductUsersAsync(product.Id, product.OwnerUserId));
        Assert.False(await _members.CanManageProductUsersAsync(product.Id, member));
        Assert.Equal(Developer, await _members.GetProductUserRoleAsync(product.Id, member));
        Assert.Null(await _members.GetProductUserRoleAsync(product.Id, int.MaxValue));
        Assert.Equal("Ada Lovelace", await _members.GetUserDisplayNameAsync(member));

        // Everybody saw the developer, so only the first change is made.
        string[] roles = ["QA Engineer", "Scrum Master", "Project Manager", "Data Scientist"];
        var changed = await Concurrency.TogetherAsync(4, index => _members.UpdateProductUserRoleAsync(product.Id, member, roles[index], product.OwnerUserId, Developer));
        Assert.Single(changed, true);
        var role = roles[Array.IndexOf(changed, true)];
        Assert.Equal(role, await _members.GetProductUserRoleAsync(product.Id, member));

        Assert.False(await _members.UpdateProductUserRoleAsync(product.Id, product.OwnerUserId, Developer, member, "CTO"));
        Assert.True(await test.WaitsForAsync(
            async (_, transaction) => Assert.True(await ProductMembershipMutationLock.TryAcquireAsync(transaction, product.Id, default)),
            () => _members.UpdateProductUserRoleAsync(product.Id, member, Developer, product.OwnerUserId, role)));
    }

    [Fact]
    public async Task Role_change_waits_for_a_running_change_of_the_membership()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        Assert.False(await test.WaitsForAsync(
            (connection, transaction) => connection.ExecuteAsync(
                "UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@member",
                new { product.Id, member },
                transaction),
            () => _members.UpdateProductUserRoleAsync(product.Id, member, "QA Engineer", product.OwnerUserId, Developer)));
    }

    [Fact]
    public async Task Permissions_are_stored_once_and_never_exceed_those_of_the_actor()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var manager = await test.Data.NewMemberAsync(product.Id, roleId: 3);
        Assert.False((await _members.GetProductUserPermissionsAsync(product.Id, member))!.CanDeleteTasks);
        Assert.Null(await _members.GetProductUserPermissionsAsync(product.Id, int.MaxValue));

        var request = new UpdateProductUserPermissionsRequest { ProductId = product.Id, UserId = member, CanDeleteTasks = true, CanAssignSupportTickets = true };
        Assert.False(await _members.UpsertProductUserPermissionsAsync(request, manager));
        Assert.All(await Concurrency.TogetherAsync(5, _ => _members.UpsertProductUserPermissionsAsync(request, product.OwnerUserId)), Assert.True);
        var stored = (await _members.GetProductUserPermissionsAsync(product.Id, member))!;
        Assert.Equal(
            (true, false, false, false, true),
            (stored.CanDeleteTasks, stored.CanManageSprints, stored.CanEditOtherTasks, stored.CanAccessDeliveryControl, stored.CanAssignSupportTickets));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Product_User_Permissions WHERE User_ID=@member", new { member }));
    }

    [Fact]
    public async Task Administrator_creates_changes_and_lists_users()
    {
        var admin = await AdministratorAsync();
        var outsider = await test.Data.UserAsync();
        var name = TestData.Unique("managed");
        var request = new CreateUserManagementRequestDto { Username = name, Mail = name + "@example.test", Name = "Alan", Surname = "Turing", Phone = "1" };

        var created = await _users.CreateUserAsync(request, "hash", admin);
        Assert.Equal((name, "Alan", "1", true, true), (created.Username, created.Name, created.Phone, created.IsActive, created.IsEmailVerified));
        Assert.True(await _users.UsernameExistsAsync(name.ToUpperInvariant()));
        Assert.True(await _users.EmailExistsAsync(request.Mail.ToUpperInvariant()));
        Assert.False(await _users.EmailExistsAsync(request.Mail, created.Id));
        await Assert.ThrowsAsync<RegistrationConflictException>(() => _users.CreateUserAsync(request, "hash", admin));

        // The principal is missing for users of old versions; the first change adds it once.
        await test.Data.ExecuteAsync("DELETE FROM dbo.Principals WHERE User_ID=@Id", new { created.Id });
        var updated = await Concurrency.TogetherAsync(
            4,
            index => _users.UpdateUserAsync(created.Id, new UpdateUserManagementRequestDto { Mail = request.Mail, Name = "N" + index, Surname = "S" }, admin));
        Assert.All(updated, Assert.True);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Principals WHERE User_ID=@Id", new { created.Id }));
        Assert.False(await _users.UpdateUserAsync(int.MaxValue, new UpdateUserManagementRequestDto { Mail = "x@example.test", Name = "N", Surname = "S" }, admin));

        Assert.True(await _users.UpdatePasswordAsync(created.Id, "new-hash", admin));
        Assert.Equal("new-hash", await test.Data.ScalarAsync<string>("SELECT Password FROM dbo.Users WHERE ID=@Id", new { created.Id }));
        Assert.Equal((name, request.Mail), await _users.GetPasswordResetTargetAsync(created.Id, admin) is { } target ? (target.Username, target.Mail) : default);
        Assert.Contains(await _users.GetUsersAsync(admin), user => user.Id == created.Id);

        Assert.False(await _users.CanManageInstanceUsersAsync(outsider));
        Assert.Empty(await _users.GetUsersAsync(outsider));
        Assert.Null(await _users.GetUserByIdAsync(created.Id, outsider));
        Assert.Null(await _users.GetPasswordResetTargetAsync(created.Id, outsider));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _users.UpdatePasswordAsync(created.Id, "stolen", outsider));
    }

    [Fact]
    public async Task One_address_belongs_to_one_user()
    {
        var admin = await AdministratorAsync();
        var mail = TestData.Unique("shared") + "@example.test";
        Assert.Equal(1, await Concurrency.CountSuccessesAsync<RegistrationConflictException>(6, _ =>
            _users.CreateUserAsync(new CreateUserManagementRequestDto { Username = TestData.Unique("managed"), Mail = mail, Name = "Alan", Surname = "Turing" }, "hash", admin)));
        Assert.Equal(1, await CountAddressAsync(mail));

        var wanted = TestData.Unique("wanted") + "@example.test";
        var users = new[] { await test.Data.UserAsync(), await test.Data.UserAsync(), await test.Data.UserAsync() };
        Assert.Equal(1, await Concurrency.CountSuccessesAsync<RegistrationConflictException>(users.Length, index =>
            _users.UpdateUserAsync(users[index], new UpdateUserManagementRequestDto { Mail = wanted, Name = "N", Surname = "S" }, admin)));
        Assert.Equal(1, await CountAddressAsync(wanted));
    }

    [Fact]
    public async Task Administrators_change_each_other_without_a_deadlock()
    {
        var admins = new[] { await AdministratorAsync(), await AdministratorAsync() };
        for (var round = 0; round < 15; round++)
        {
            Assert.All(await Concurrency.TogetherAsync(4, index => index < 2
                ? _users.UpdatePasswordAsync(admins[index], "hash", admins[1 - index])
                : _users.UpdateUserAsync(
                    admins[index - 2],
                    new UpdateUserManagementRequestDto { Mail = $"admin-{admins[index - 2]}@example.test", Name = "N", Surname = "S" },
                    admins[3 - index])),
                    Assert.True);
        }
    }

    [Fact]
    public async Task Administration_waits_for_a_running_withdrawal_of_the_right()
    {
        var admin = await AdministratorAsync();
        var userId = await test.Data.UserAsync();
        Assert.True(await _users.CanManageInstanceUsersAsync(admin));
        var failure = await test.WaitsForAsync(
            (connection, transaction) => connection.ExecuteAsync("UPDATE dbo.Enterprise_UserManagement_Grants SET IsEnabled=0 WHERE UserId=@admin", new { admin }, transaction),
            () => Record.ExceptionAsync(() => _users.UpdatePasswordAsync(userId, "stolen", admin)));
        Assert.IsType<UnauthorizedAccessException>(failure);
        Assert.False(await _users.CanManageInstanceUsersAsync(admin));
    }

    [Fact]
    public async Task Profile_shows_the_work_in_one_product()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        await test.Data.DepartmentAsync(product.Id, member);
        var done = await test.Data.TaskAsync(product);
        var open = await test.Data.TaskAsync(product);
        await test.Data.ExecuteAsync("UPDATE dbo.Tasks SET AssigneeId=@member WHERE Id IN (@done, @open)", new { member, done, open });
        await test.Data.ExecuteAsync("UPDATE dbo.Tasks SET ProductColumnId=@DoneColumnId WHERE Id=@done", new { product.DoneColumnId, done });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.TimeEntries (ProductId, Hours, Date, DeveloperId, CreatedBy)
            VALUES (@Id, 1.25, @today, @member, @member)
            """, new { product.Id, today = TurkeyTime.Now.Date, member });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Status, Created_By, Assigned_To, Completed_At, Is_Deleted)
            VALUES (@Id, 't', 'resolved', @member, @member, @now, 0)
            """, new { product.Id, member, now = TurkeyTime.Now });
        using var files = new TemporaryFolder();
        var profiles = Profiles(files);

        var profile = await profiles.GetProfileAsync(product.Id, member);
        Assert.Equal(("Ada", "Lovelace", 2, 1, 1.25, 1), (profile.Name, profile.SurName, profile.TotalTasks, profile.CompletedTasks, profile.HoursLogged, profile.ResolvedTickets));
        Assert.StartsWith("department-", profile.Department);
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", profile.Insert_Date);
        Assert.Equal((product.Id, "Ada Lovelace"), Assert.Single(profile.Products.Select(item => (item.Id, item.ManagerName))));
        var foreign = await profiles.GetProfileAsync((await test.Data.ProductAsync()).Id, member);
        Assert.Equal(("", 0, 0.0), (foreign.Name, foreign.TotalTasks, foreign.HoursLogged));
    }

    [Fact]
    public async Task Own_profile_and_avatar_can_be_changed()
    {
        var userId = await test.Data.UserAsync("user-" + Guid.NewGuid().ToString("N")[..8]);
        using var files = new TemporaryFolder();
        var profiles = Profiles(files);
        var names = new UserDisplayInfoProvider(test.Configuration);

        Assert.True(await profiles.UpdateProfileAsync(userId, new UpdateUserProfileRequest { Name = " Grace ", SurName = "Hopper", Description = "text" }));
        Assert.False(await profiles.UpdateProfileAsync(int.MaxValue, new UpdateUserProfileRequest { Name = "x" }));
        var avatar = await profiles.SaveAvatarAsync(userId, "me.png", [1, 2, 3]);
        var info = await names.GetUserDisplayInfoAsync(userId);
        Assert.Equal(("Grace Hopper", avatar), (info.DisplayName, info.AvatarUrl));
        Assert.Single(files.Files);

        await Assert.ThrowsAsync<InvalidOperationException>(() => profiles.SaveAvatarAsync(int.MaxValue, "me.png", [1]));
        Assert.Single(files.Files);
        await profiles.DeleteAvatarAsync(userId);
        Assert.Null((await names.GetUserDisplayInfoAsync(userId)).AvatarUrl);
    }

    [Fact]
    public async Task Avatar_in_object_storage_keeps_its_reference()
    {
        var userId = await test.Data.UserAsync();
        using var files = new TemporaryFolder();
        var configuration = test.ConfigurationWith(("FileStorage:RootPath", files.Path), ("Storage:Provider", "R2"));
        var profiles = new UserProfileRepository(configuration, files, new PrivateStorageRouter(configuration, files, new DiscardingStorage()));
        var avatar = await profiles.SaveAvatarAsync(userId, "me.png", [1, 2, 3]);
        Assert.Equal("r2:v1/avatars/" + avatar.Split('/')[^1],
            await test.Data.ScalarAsync<string>("SELECT StorageReference FROM dbo.PrivateAvatarObjects WHERE PublicPath=@avatar AND UserId=@userId", new { avatar, userId }));
    }

    private Task<int> CountAddressAsync(string mail) => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Mail=@mail", new { mail });

    private async Task<int> AdministratorAsync()
    {
        var userId = await test.Data.UserAsync();
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Enterprise_UserManagement_Grants (UserId, IsEnabled, GrantedByOperator, ChangeReason)
            VALUES (@userId, 1, 'test', 'test')
            """, new { userId });
        return userId;
    }

    private UserProfileRepository Profiles(TemporaryFolder folder) => new(test.ConfigurationWith(("FileStorage:RootPath", folder.Path)), folder);

    private sealed class DiscardingStorage : IPrivateObjectStorage
    {
        public Task UploadAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<PrivateObjectMetadata?> GetMetadataAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<PrivateObjectMetadata?>(null);
    }

    private sealed class TemporaryFolder : IWebHostEnvironment, IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("taskrite-test-").FullName;
        public string[] Files => Directory.GetFiles(Path, "*", SearchOption.AllDirectories);
        public void Dispose() => Directory.Delete(Path, recursive: true);

        public string ApplicationName { get; set; } = "";
        public string EnvironmentName { get; set; } = "";
        public string ContentRootPath { get => Path; set => throw new NotSupportedException(); }
        public string WebRootPath { get => Path; set => throw new NotSupportedException(); }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
