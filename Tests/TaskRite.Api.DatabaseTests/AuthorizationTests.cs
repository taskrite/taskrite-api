using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class AuthorizationTests(TestDatabase test)
{
    [Fact]
    public async Task Members_read_tasks_and_need_a_grant_to_change_those_of_others()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var outsider = await test.Data.UserAsync();
        var task = await test.Data.TaskAsync(product);
        await using var connection = await test.OpenAsync();

        Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, product.Id, member));
        Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, product.Id, outsider));
        Assert.Equal([task], await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, null, member, [task]));
        Assert.Empty(await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, product.Id, outsider, [task]));

        Assert.Equal(product.Id, await TaskWriteAuthorization.GetActiveTaskProductIdAsync(connection, task, default));
        Assert.Null(await TaskWriteAuthorization.GetActiveTaskProductIdAsync(connection, int.MaxValue, default));
        Assert.True(await TaskWriteAuthorization.CanEditAsync(connection, task, product.Id, product.OwnerUserId));
        Assert.False(await TaskWriteAuthorization.CanEditAsync(connection, task, product.Id, member));
        Assert.False(await TaskWriteAuthorization.CanDeleteAsync(connection, product.Id, member));
        await test.Data.ExecuteAsync(
            """
            INSERT INTO dbo.Product_User_Permissions (Product_ID, User_ID, Can_Edit_Other_Tasks, Can_Delete_Tasks)
            VALUES (@Id, @member, 1, 0)
            """, new { product.Id, member });
        Assert.True(await TaskWriteAuthorization.CanEditAsync(connection, task, product.Id, member));
        Assert.True(await TaskWriteAuthorization.CanEditAnyAsync(connection, product.Id, member));
        Assert.False(await TaskWriteAuthorization.CanDeleteAsync(connection, product.Id, member));
        Assert.False(await TaskWriteAuthorization.CanManageSprintsAsync(connection, product.Id, member));
        Assert.True(await InteractiveTicketAuthorization.CanAssignAsync(connection, product.Id, product.OwnerUserId));
        Assert.False(await InteractiveTicketAuthorization.CanAssignAsync(connection, product.Id, member));
    }

    [Fact]
    public async Task Membership_cannot_end_while_a_transaction_relies_on_it()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginLockingTransactionAsync();
        Assert.True(await ProductMutationAccess.AuthorizeAsync(connection, transaction, product.Id, member));

        var removal = test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED = 1 WHERE Product_ID = @Id AND User_ID = @member", new { product.Id, member });
        Assert.NotSame(removal, await Task.WhenAny(removal, Task.Delay(500)));
        await transaction.CommitAsync();
        Assert.Equal(1, await removal);
        Assert.False(await ProductMembershipAccess.HasAccessAsync(connection, product.Id, member));
    }

    [Fact]
    public async Task Shared_membership_locks_exclude_only_a_change()
    {
        var product = await test.Data.ProductAsync();
        await using var first = await test.OpenAsync();
        await using var firstReader = await first.BeginTransactionAsync();
        await using var second = await test.OpenAsync();
        await using var secondReader = await second.BeginTransactionAsync();
        Assert.True(await ProductMembershipMutationLock.TryAcquireSharedAsync(firstReader, product.Id, default));
        Assert.True(await ProductMembershipMutationLock.TryAcquireSharedAsync(secondReader, product.Id, default));
        await secondReader.CommitAsync();

        await using var third = await test.OpenAsync();
        await using var writer = await third.BeginTransactionAsync();
        var change = ProductMembershipMutationLock.TryAcquireAsync(writer, product.Id, default);
        Assert.NotSame(change, await Task.WhenAny(change, Task.Delay(400)));
        await firstReader.CommitAsync();
        Assert.True(await change);
    }

    [Theory]
    [InlineData("mail", "", true)]
    [InlineData("task-assigned", "", false)]
    [InlineData("mail", "/tasks?productId={own}", true)]
    [InlineData("mail", "/tasks?a=1&PRODUCTID={own}&b=2", true)]
    [InlineData("mail", "/tasks?productId={foreign}", false)]
    [InlineData("mail", "/tasks?productId={own}&productId={own}", false)]
    [InlineData("mail", "/tasks?productId={own}x", false)]
    [InlineData("mail", "/crm/products/{own}/board", true)]
    [InlineData("mail", "/crm/products/{own}", true)]
    [InlineData("mail", "/crm/products/{foreign}/board", false)]
    [InlineData("mail", "/crm/products/{own}/board?productId={own}", true)]
    [InlineData("mail", "/crm/products/{foreign}/board?productId={own}", false)]
    [InlineData("mail", "/crm/products/", false)]
    public async Task Notification_is_visible_only_while_its_product_is(string icon, string url, bool visible)
    {
        var own = await test.Data.ProductAsync();
        var foreign = await test.Data.ProductAsync();
        var userId = await test.Data.NewMemberAsync(own.Id);
        url = url.Replace("{own}", own.Id.ToString()).Replace("{foreign}", foreign.Id.ToString());
        await test.Data.ExecuteAsync(
            """
            INSERT INTO dbo.Messages (User_ID, Title, Content, Category, Is_Read, Action_URL, Icon)
            VALUES (@userId, 't', 'c', 'notification', 0, @url, @icon)
            """, new { userId, url, icon });
        await using var connection = await test.OpenAsync();
        Assert.Equal(visible ? 1 : 0, await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Messages Messages WHERE User_ID=@UserId AND " + NotificationRecipientAccess.VisibleSql(connection.Dialect()), new { UserId = userId }));
    }

    [Fact]
    public async Task Text_that_does_not_fit_is_refused_before_it_is_stored()
    {
        await using var connection = await test.OpenAsync();
        await SqlTextStorage.RequireAsync(connection, null, default, new StoredText("dbo.Products", "Name", new string('ğ', 200), "Name"));
        await Assert.ThrowsAsync<TaskRite.Api.Application.Common.StorageValidationException>(
            () => SqlTextStorage.RequireAsync(connection, null, default, new StoredText("dbo.Products", "Name", new string('x', 201), "Name")));
    }

    [Fact]
    public async Task Broadcasts_reach_active_users_of_the_product()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var inactive = await test.Data.NewMemberAsync(product.Id);
        await test.Data.UserAsync();
        await test.Data.ExecuteAsync("UPDATE dbo.Users SET Is_Active = 0 WHERE ID = @inactive", new { inactive });
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var recipients = await NotificationRecipientAccess.BroadcastRecipientsAsync(connection, transaction, product.Id, default);
        Assert.Equal(new[] { product.OwnerUserId, member }.Order(), recipients.Order());
        Assert.True(await NotificationRecipientAccess.AllowedAsync(connection, transaction, product.Id, member, default));
        Assert.False(await NotificationRecipientAccess.AllowedAsync(connection, transaction, product.Id, inactive, default));
    }

    [Fact]
    public async Task Content_of_others_needs_the_matching_permission()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        Assert.Equal((true, true), await MayAsync(product.OwnerUserId));
        Assert.Equal((false, false), await MayAsync(member));
        await test.Data.ExecuteAsync(
            """
            INSERT INTO dbo.Product_User_Permissions (Product_ID, User_ID, Can_Delete_Tasks, Can_Assign_Support_Tickets)
            VALUES (@Id, @member, 1, 0)
            """, new { product.Id, member });
        Assert.Equal((true, false), await MayAsync(member));
        await test.Data.ExecuteAsync("""
            UPDATE dbo.Product_User_Permissions
            SET Can_Delete_Tasks = 0, Can_Assign_Support_Tickets = 1
            WHERE User_ID = @member
            """, new { member });
        Assert.Equal((false, true), await MayAsync(member));

        async Task<(bool, bool)> MayAsync(int userId) => (
            await test.Data.ScalarAsync<bool>(MemberPermissionSql.DeleteTaskContent, new { ProductId = product.Id, UserId = userId }),
            await test.Data.ScalarAsync<bool>(MemberPermissionSql.ManageSupportTickets, new { ProductId = product.Id, UserId = userId }));
    }

    [Fact]
    public async Task Ticket_is_open_to_its_people_and_its_departments()
    {
        var product = await test.Data.ProductAsync();
        var creator = await test.Data.NewMemberAsync(product.Id);
        var colleague = await test.Data.NewMemberAsync(product.Id);
        var other = await test.Data.NewMemberAsync(product.Id);
        var department = await test.Data.DepartmentAsync(product.Id, colleague);
        var ticket = await test.Data.InsertAsync(
            """
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Created_By, To_Department, Is_Deleted)
            VALUES (@Id, 't', @creator, @department, 0)
            """, new { product.Id, creator, department }, "ID");
        await using var connection = await test.OpenAsync();
        var access = new WorkItemAccessService(test.Configuration, new ProductAccessService(test.Configuration));

        Assert.Equal((true, false, false), await RightsAsync(creator));
        Assert.Equal((true, true, true), await RightsAsync(colleague));
        Assert.Equal((false, false, false), await RightsAsync(other));
        await using (var transaction = await connection.BeginTransactionAsync())
            Assert.True(await InteractiveTicketAuthorization.CanReadAsync(connection, transaction, product.Id, ticket, creator));

        Assert.Equal(product.Id, await access.GetSupportTicketProductIdAsync(ticket));
        Assert.True(await access.CanAccessSupportTicketAsync(ticket, creator));
        Assert.False(await access.CanAccessSupportTicketAsync(ticket, other));
        Assert.True(await access.CanAccessSupportTicketProductAsync(product.Id, colleague));
        Assert.False(await access.CanAccessSupportTicketProductAsync(product.Id, creator));

        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Product_User_Permissions (Product_ID, User_ID, Can_Assign_Support_Tickets)
            VALUES (@Id, @other, 1)
            """, new { product.Id, other });
        Assert.True(await InteractiveTicketAuthorization.CanAssignAsync(connection, product.Id, other));

        async Task<(bool, bool, bool)> RightsAsync(int userId) => (
            await InteractiveTicketAuthorization.CanReadAsync(connection, product.Id, ticket, userId),
            await InteractiveTicketAuthorization.CanDeleteAsync(connection, product.Id, ticket, userId),
            await InteractiveTicketAuthorization.CanUseDepartmentScopeAsync(connection, product.Id, ticket, userId));
    }

    [Fact]
    public async Task Chat_and_task_access_follow_membership()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var outsider = await test.Data.UserAsync();
        var task = await test.Data.TaskAsync(product);
        var department = await test.Data.DepartmentAsync(product.Id, member);
        var group = await test.Data.InsertAsync("INSERT INTO dbo.ChatGroups (Name, ProductId, CreatedBy) VALUES ('g', @Id, @member)", new { product.Id, member });
        foreach (var userId in new[] { member, outsider })
            await test.Data.ExecuteAsync("INSERT INTO dbo.ChatGroupMembers (GroupId, UserId) VALUES (@group, @userId)", new { group, userId });
        var message = await test.Data.InsertAsync("INSERT INTO dbo.ChatMessages (GroupId, UserId, Message) VALUES (@group, @member, 'm')", new { group, member });
        var ticket = await test.Data.InsertAsync(
            """
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Created_By, From_Department, Is_Deleted)
            VALUES (@Id, 't', @member, @department, 0)
            """, new { product.Id, member, department }, "ID");
        var access = new WorkItemAccessService(test.Configuration, new ProductAccessService(test.Configuration));

        Assert.Equal(product.Id, await access.GetChatGroupProductIdAsync(group));
        Assert.Null(await access.GetChatGroupProductIdAsync(int.MaxValue));
        Assert.Equal(product.Id, await access.GetTaskProductIdAsync(task));
        Assert.True(await access.CanAccessChatMessageAsync(message, member));
        Assert.False(await access.CanAccessChatMessageAsync(message, outsider));
        Assert.False(await access.CanAccessChatGroupAsync(group, product.OwnerUserId));
        Assert.True(await access.CanAccessTaskAsync(task, member));
        Assert.False(await access.CanAccessTaskAsync(task, outsider));
        Assert.Equal([task], await access.GetReadableTaskIdsAsync(product.Id, member, [task, int.MaxValue]));
        Assert.True(await access.CanLinkSupportTicketToChatGroupAsync(ticket, group, member));
        Assert.False(await access.CanLinkSupportTicketToChatGroupAsync(ticket, group, outsider));
    }
}
