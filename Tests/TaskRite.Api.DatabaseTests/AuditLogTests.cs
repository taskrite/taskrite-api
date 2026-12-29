using System.Text.Json;
using TaskRite.Api.Application.Audit.Models;
using TaskRite.Api.Infrastructure.Audit;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class AuditLogTests(TestDatabase test)
{
    private readonly AuditLogRepository _audit = new(test.Configuration);

    [Fact]
    public async Task Snapshot_names_the_user()
    {
        var name = TestData.Unique("user");
        var user = await test.Data.UserAsync(name);
        var snapshot = await _audit.GetUserSnapshotAsync(user);
        Assert.Equal((user, "Ada Lovelace", name, $"{name}@example.test"), (snapshot.UserId, snapshot.DisplayName, snapshot.Username, snapshot.Email));
        await test.Data.ExecuteAsync("UPDATE dbo.User_Profiles SET Name = ' ', Surname = NULL WHERE User_ID = @user", new { user });
        Assert.Equal(name, (await _audit.GetUserSnapshotAsync(user)).DisplayName);
        await test.Data.ExecuteAsync("UPDATE dbo.Users SET Username = '' WHERE ID = @user", new { user });
        Assert.Equal("User", (await _audit.GetUserSnapshotAsync(user)).DisplayName);
        Assert.Equal(-1, (await _audit.GetUserSnapshotAsync(-1)).UserId);
    }

    [Fact]
    public async Task Audit_is_open_to_managers_and_to_the_creator_of_a_department()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var managerRole = await test.Data.ScalarAsync<int>("SELECT MIN(Id) FROM dbo.ProductRoles WHERE CanManageMembers = 1");
        var manager = await test.Data.NewMemberAsync(product.Id, managerRole);
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name, Created_By) VALUES (@Id, 'Sales', @member)", new { product.Id, member }, "ID");

        foreach (var (user, seesProduct, seesDepartment) in new[]
        {
            (product.OwnerUserId, true, true),
            (manager, true, true),
            (member, false, true),
            (await test.Data.UserAsync(), false, false)
        })
        {
            Assert.Equal(seesProduct, await _audit.CanViewProductAuditAsync(product.Id, user));
            Assert.Equal(seesDepartment, await _audit.CanViewDepartmentAuditAsync(product.Id, department, user));
        }
    }

    [Fact]
    public async Task Entries_are_filtered_counted_and_paged()
    {
        var product = await test.Data.ProductAsync();
        var (id, owner) = (product.Id, product.OwnerUserId);
        var member = await test.Data.NewMemberAsync(id);
        await test.Data.ExecuteAsync("UPDATE dbo.User_Profiles SET AvatarUrl = 'owner.png', Description = 'Deleted' WHERE User_ID = @owner", new { owner });
        await AddAsync(new() { Action = "TaskCreated", EntityType = "Task", EntityId = "17", EntityDisplayName = "Şema [v2]", ChangedFieldsJson = "[\"Title\",\"Status\"]" }, -10);
        await AddAsync(
            new()
            {
                Action = "TaskDeleted",
                EntityType = "Task",
                EntityId = "18",
                Severity = "Critical",
                IsSuccess = false,
                TargetUserId = member,
                TargetDisplayNameSnapshot = "Grace",
                ChangedFieldsJson = "{\"a\":1}"
            },
            -2);
        await AddAsync(new() { Action = "MemberAdded", EntityType = "Member", ActorUserId = member, Description = "C:\\logs", ChangedFieldsJson = "broken" }, -1);

        async Task AddAsync(AuditLogRecord record, int day)
        {
            record.ProductId = id;
            if (record.ActorUserId == 0)
                record.ActorUserId = owner;
            await _audit.InsertAsync(record);
            await test.Data.ExecuteAsync("""
                UPDATE dbo.Audit_Logs
                SET CreatedAt = @at
                WHERE Id = (SELECT MAX(Id) FROM dbo.Audit_Logs WHERE ProductId = @id)
                """, new { at = DateTime.UtcNow.Date.AddDays(day).AddHours(12), id });
        }
        async Task<string> FindAsync(Action<ProductAuditLogQuery> change)
        {
            var query = new ProductAuditLogQuery { ProductId = id };
            change(query);
            var page = await _audit.GetProductAuditLogsAsync(query);
            Assert.Equal((page.TotalCount, page.TotalCount), (page.Items.Count, page.Summary.TotalEvents));
            return string.Join(" ", page.Items.Select(item => item.Action));
        }

        Assert.Equal("MemberAdded TaskDeleted TaskCreated", await FindAsync(_ => { }));
        Assert.Equal("TaskCreated TaskDeleted MemberAdded", await FindAsync(query => query.SortDirection = "ASC"));
        Assert.Equal("TaskCreated", await FindAsync(query => query.Search = " şema [V2] "));
        Assert.Equal("MemberAdded", await FindAsync(query => query.Search = "c:\\LOGS"));
        Assert.Equal("TaskDeleted", await FindAsync(query => query.Search = "18"));
        Assert.Equal("TaskDeleted", await FindAsync(query => query.Search = "grace"));
        Assert.Equal("", await FindAsync(query => query.Search = "~"));
        Assert.Equal("TaskCreated", await FindAsync(query => query.Action = "taskcreated"));
        Assert.Equal("MemberAdded", await FindAsync(query => query.EntityType = "Member"));
        Assert.Equal("MemberAdded", await FindAsync(query => query.ActorUserId = member));
        Assert.Equal("TaskDeleted", await FindAsync(query => query.TargetUserId = member));
        Assert.Equal("TaskDeleted", await FindAsync(query => query.Severity = "critical"));
        Assert.Equal("MemberAdded TaskCreated", await FindAsync(query => query.IsSuccess = true));
        Assert.Equal("TaskDeleted", await FindAsync(query => (query.DateFrom, query.DateTo) = (DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-2))));

        var first = await _audit.GetProductAuditLogsAsync(new() { ProductId = id, PageSize = 2 });
        Assert.Equal((3, 2, 1), (first.TotalCount, first.TotalPages, first.Page));
        Assert.Equal([0, 1], first.Items.Select(item => item.ChangedFieldCount));
        Assert.Equal((3, 1, 1, 2, 2, DateTime.UtcNow.Date.AddDays(-1).AddHours(12)),
            (
                first.Summary.TotalEvents,
                first.Summary.CriticalEvents,
                first.Summary.FailedEvents,
                first.Summary.UniqueActors,
                first.Summary.ChangesThisWeek,
                first.Summary.LastActivity));
        var last = Assert.Single((await _audit.GetProductAuditLogsAsync(new() { ProductId = id, PageSize = 2, Page = 2 })).Items);
        Assert.Equal(("TaskCreated", 2, "owner.png", "17", true), (last.Action, last.ChangedFieldCount, last.ActorAvatarUrl, last.EntityId, last.IsSuccess));
        var none = await _audit.GetProductAuditLogsAsync(new() { ProductId = (await test.Data.ProductAsync()).Id });
        Assert.Equal((0, 0, null), (none.TotalCount, none.Summary.CriticalEvents, none.Summary.LastActivity));
    }

    [Fact]
    public async Task Department_entries_stay_out_of_the_product_list()
    {
        var product = await test.Data.ProductAsync();
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, 'Sales')", new { product.Id }, "ID");
        await _audit.InsertAsync(new()
        {
            ProductId = product.Id,
            DepartmentId = department,
            ActorUserId = product.OwnerUserId,
            Action = "Changed",
            EntityType = "Department",
            OldValuesJson = "{\"Name\":\"ş\"}",
            ChangedFieldsJson = "[\"Name\"]",
            MetadataJson = "broken"
        });
        await _audit.InsertAsync(new() { ProductId = product.Id, ActorUserId = product.OwnerUserId, Action = "Changed", EntityType = "Product" });

        Assert.Equal("Product", Assert.Single((await _audit.GetProductAuditLogsAsync(new() { ProductId = product.Id, DepartmentId = department })).Items).EntityType);
        var entry = Assert.Single((await _audit.GetDepartmentAuditLogsAsync(new() { ProductId = product.Id, DepartmentId = department })).Items);
        Assert.InRange(entry.CreatedAt, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(2));
        Assert.Empty((await _audit.GetDepartmentAuditLogsAsync(new() { ProductId = product.Id })).Items);

        var detail = (await _audit.GetDepartmentAuditLogDetailAsync(product.Id, department, entry.Id))!;
        Assert.Equal(
            ("ş", "Backend", "Info", true, 1),
            (((JsonElement)detail.OldValues!).GetProperty("Name").GetString(), detail.Source, detail.Severity, detail.IsSuccess, detail.ChangedFieldCount));
        Assert.Equal(["Name"], detail.ChangedFields);
        Assert.Null(detail.Metadata);
        Assert.Null(await _audit.GetAuditLogDetailAsync(product.Id, entry.Id));
        var ofProduct = Assert.Single((await _audit.GetProductAuditLogsAsync(new() { ProductId = product.Id })).Items);
        Assert.Equal("Product", (await _audit.GetAuditLogDetailAsync(product.Id, ofProduct.Id))!.EntityType);
    }
}
