using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.Departments.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProductAndDepartmentAuditEntriesTests
{
    [Fact]
    public void Unchanged_product_has_no_update_record()
        => Assert.Null(ProductAuditEntries.ProductUpdated(Product(), Product()));

    [Fact]
    public void Product_update_lists_only_changed_fields()
    {
        var after = Product();
        after.Name = "New";
        after.Status = false;

        var entry = ProductAuditEntries.ProductUpdated(Product(), after);

        Assert.NotNull(entry);
        Assert.Equal(new[] { "name", "status" }, entry.ChangedFields);
        Assert.Equal(AuditSeverities.Info, entry.Severity);
    }

    [Fact]
    public void New_product_manager_is_a_warning()
    {
        var after = Product();
        after.ManagerUserId = 6;

        Assert.Equal(AuditSeverities.Warning, ProductAuditEntries.ProductUpdated(Product(), after)!.Severity);
    }

    [Theory]
    [InlineData(true, AuditActions.ProductActivated)]
    [InlineData(false, AuditActions.ProductDeactivated)]
    public void Status_change_names_the_new_state(bool active, string action)
    {
        var before = Product();
        before.Status = !active;
        var after = Product();
        after.Status = active;

        Assert.Equal(action, ProductAuditEntries.StatusChanged(before, after).Action);
    }

    [Fact]
    public void Unchanged_department_has_no_records()
        => Assert.Empty(DepartmentAuditEntries.Updated(Department(), Department()));

    [Fact]
    public void Department_update_adds_records_for_name_and_description_but_not_for_email()
    {
        var after = Department();
        after.Name = "New";
        after.Description = "New text";
        after.Email = "new@example.test";

        var entries = DepartmentAuditEntries.Updated(Department(), after);

        Assert.Equal(
            new[] { AuditActions.DepartmentUpdated, AuditActions.DepartmentNameChanged, AuditActions.DepartmentDescriptionChanged },
            entries.Select(entry => entry.Action));
        Assert.Equal(new[] { "name", "description", "email" }, entries[0].ChangedFields);
        Assert.Equal(new[] { "name" }, entries[1].ChangedFields);
    }

    private static ProductAuditSnapshot Product() => new() { Id = 1, Name = "Old", Description = "Text", ManagerUserId = 5, Status = true };

    private static DepartmentAuditSnapshot Department() => new() { Id = 2, ProductId = 1, Name = "Old", Description = "Text", Email = "old@example.test" };
}
