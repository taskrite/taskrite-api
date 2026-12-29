using System.Text.RegularExpressions;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>
/// Ownership evidence for product-scoped routes that take an object id (task, sub-task, column, sprint,
/// schedule, request, saved view, department). Each test pins the order that keeps another product's
/// object out of reach: the object's own product is read from the database, the caller's access to that
/// product is checked, and only then is anything read back or changed. A refactor that drops or reorders
/// the check fails here. These read the source, so they need no SQL Server.
/// </summary>
public sealed class ProductIsolationEvidenceTests
{
    private const string Tasks = "src/TaskRite.Api.Infrastructure/Tasks/";

    // ---- Task planning (dependencies, relations, parent Epic, watchers, WIP limit, sprint notes) ----

    [Fact]
    public void A_dependency_can_only_link_two_tasks_of_the_same_product()
    {
        var method = Method(Tasks + "TaskLinkService.cs", "AddDependencyAsync");
        AssertOrder(method, "LockTaskPairAsync", "TaskAccessPolicy.HasProductAccessAsync");
        AssertOrder(method, "TaskWriteAuthorization.CanEditAsync", "blockingProductId != productId");
        AssertOrder(method, "blockingProductId != productId", "INSERT INTO dbo.TaskDependencies");
        Assert.Contains("SELECT Id, ProductId FROM dbo.Tasks", Source(Tasks + "TaskLinkService.cs"));
    }

    [Fact]
    public void A_relation_can_only_link_two_tasks_of_the_same_product()
    {
        var method = Method(Tasks + "TaskLinkService.Relations.cs", "AddRelationAsync");
        AssertOrder(method, "LockTaskPairAsync", "TaskAccessPolicy.HasProductAccessAsync");
        AssertOrder(method, "TaskWriteAuthorization.CanEditAsync", "relatedProductId != productId");
        AssertOrder(method, "relatedProductId != productId", "INSERT INTO dbo.TaskRelations");
    }

    [Fact]
    public void Removing_a_dependency_or_relation_checks_the_task_first()
    {
        AssertOrder(Method(Tasks + "TaskLinkService.cs", "RemoveDependencyAsync"),
            "TaskWriteAuthorization.CanEditAsync", "DELETE FROM dbo.TaskDependencies");
        AssertOrder(Method(Tasks + "TaskLinkService.Relations.cs", "RemoveRelationAsync"),
            "TaskWriteAuthorization.CanEditAsync", "DELETE FROM dbo.TaskRelations");
    }

    [Fact]
    public void The_parent_Epic_must_belong_to_the_same_product()
    {
        var planning = Method(Tasks + "TaskPlanningService.cs", "UpdatePlanningAsync");
        AssertOrder(planning, "TaskWriteAuthorization.CanEditAsync", "ValidateHierarchyAsync");
        AssertOrder(planning, "ValidateHierarchyAsync", "UPDATE dbo.Tasks");
        Assert.Contains("parent.Value.ProductId != task.ProductId", Source(Tasks + "TaskPlanningService.cs"));
    }

    [Fact]
    public void Watchers_are_read_and_changed_only_after_product_access()
    {
        AssertOrder(Method(Tasks + "TaskWatcherService.cs", "SetWatchingAsync"),
            "TaskAccessPolicy.HasProductAccessAsync", "INSERT INTO dbo.TaskWatchers");
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync", Method(Tasks + "TaskWatcherService.cs", "GetWatchersAsync"));
    }

    [Fact]
    public void Wip_limit_and_sprint_notes_resolve_the_product_from_the_object()
    {
        var wip = Method(Tasks + "TaskPlanningService.cs", "UpdateWipLimitAsync");
        AssertOrder(wip, "SELECT ProductId FROM dbo.ProductColumns WHERE Id = @columnId", "ProductMutationAccess.AuthorizeAsync");
        AssertOrder(wip, "ProductMutationAccess.AuthorizeAsync", "UPDATE dbo.ProductColumns");

        var notes = Method(Tasks + "TaskPlanningService.cs", "UpdateSprintNotesAsync");
        AssertOrder(notes, "SELECT ProductId FROM dbo.TaskSprints WHERE Id = @sprintId", "TaskWriteAuthorization.CanManageSprintsAsync");
        AssertOrder(notes, "TaskWriteAuthorization.CanManageSprintsAsync", "UPDATE dbo.TaskSprints");
    }

    // ---- Sub-tasks, attachments, history ----

    [Theory]
    [InlineData("ListAsync", "FROM TaskSubTasks")]
    [InlineData("CreateAsync", "INSERT INTO TaskSubTasks")]
    [InlineData("UpdateAsync", "UPDATE TaskSubTasks")]
    [InlineData("DeleteAsync", "DELETE FROM TaskSubTasks")]
    public void Sub_tasks_are_reached_only_through_an_authorized_parent_task(string action, string statement)
    {
        AssertOrder(Method(Tasks + "TaskSubTaskService.cs", action), "AuthorizeTaskAccessAsync(taskId, userId)", statement);
    }

    [Fact]
    public void A_sub_task_or_attachment_id_must_belong_to_the_task_in_the_route()
    {
        var subTasks = Source(Tasks + "TaskSubTaskService.cs");
        Assert.Contains("WHERE Id = @Id AND TaskId = @TaskId", subTasks);
        Assert.Contains("DELETE FROM TaskSubTasks WHERE Id = @Id AND TaskId = @TaskId", subTasks);
        Assert.Contains("DELETE FROM TaskAttachments WHERE Id = @Id AND TaskId = @TaskId", Source(Tasks + "TaskAttachmentService.cs"));
        AssertOrder(Method(Tasks + "TaskAttachmentService.cs", "DeleteAttachmentAsync"), "HasProductAccessAsync(connection, task.ProductId", "DELETE FROM TaskAttachments");
        AssertOrder(Method(Tasks + "TaskHistoryService.cs", "GetHistoryAsync"), "HasProductAccessAsync(connection, productId.Value", "FROM");
    }

    // ---- Saved views ----

    [Fact]
    public void A_saved_view_is_deleted_only_by_its_owner_in_a_product_they_can_see()
    {
        var delete = Method(Tasks + "TaskSavedViewService.cs", "DeleteAsync");
        Assert.Contains("WHERE Id = @viewId AND UserId = @userId", delete);
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync", Method(Tasks + "TaskSavedViewService.cs", "ListAsync"));
        AssertOrder(Method(Tasks + "TaskSavedViewService.cs", "CreateAsync"), "TaskAccessPolicy.HasProductAccessAsync", "dbo.TaskSavedViews");
    }

    // ---- Product columns ----

    [Fact]
    public void A_product_column_is_returned_only_to_a_member_of_its_product()
    {
        var get = Method("src/TaskRite.Api.Application/ProductColumns/ProductColumnService.cs", "GetAsync");
        AssertOrder(get, "_repository.GetAsync(id", "HasProductAccessAsync(column.ProductId");
        AssertOrder(get, "HasProductAccessAsync(column.ProductId", "Success(column)");
    }

    // ---- Departments, products, invitations ----

    [Fact]
    public void A_department_member_role_is_set_only_by_the_product_manager_inside_that_product()
    {
        var method = Method("src/TaskRite.Api.Application/Departments/DepartmentMemberService.cs", "SetMemberRoleAsync");
        AssertOrder(Method("src/TaskRite.Api.Application/Departments/DepartmentAccessGuard.cs", "ValidateProductManagerAsync"),
            "_repository.IsProductManagerAsync(productId, _currentUser.UserId", "OperationResult.Forbidden(forbiddenMessage)");
        AssertOrder(method, "ValidateProductManagerAsync(productId", "DepartmentExistsAsync(productId, departmentId");
        AssertOrder(method, "DepartmentExistsAsync(productId, departmentId", "ActiveDepartmentMemberExistsAsync(departmentId, userId");
    }

    [Fact]
    public void Products_and_invitations_are_changed_only_by_their_manager_or_invitee()
    {
        var products = "src/TaskRite.Api.Application/Products/ProductService.cs";
        AssertOrder(Method(products, "UpdateAsync"), "ValidateManagerAsync(id", "_repository.UpdateProductAsync(id");
        AssertOrder(Method(products, "GetTeamAsync"), "ValidateProductAccessOrManagerAsync(id", "_members.GetTeamAsync(id");
        var invitations = "src/TaskRite.Api.Application/Products/ProductInvitationService.cs";
        AssertOrder(Method(invitations, "CancelInvitationAsync"), "IsProductManagerAsync(invitation.ProductId", "_invitations.CancelInvitationAsync(id");
        AssertOrder(Method(invitations, "RejectInvitationAsync"), "invitation.InvitedUserId != _currentUser.UserId", "_invitations.RejectInvitationAsync(id");
    }

    // ---- helpers ----

    private static string Source(string relativePath)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
                return File.ReadAllText(path).Replace("\r\n", "\n");
        }
        Assert.Fail(relativePath + " not found");
        return "";
    }

    /// <summary>The body of the first public method with this name, up to the next member.</summary>
    private static string Method(string relativePath, string name)
    {
        var source = Source(relativePath);
        var start = Regex.Match(source, @"\n    public [^\n]*\b" + Regex.Escape(name) + @"\(");
        Assert.True(start.Success, $"{name} not found in {relativePath}");
        var end = Regex.Match(source[(start.Index + 1)..], @"\n    (public|private|internal|protected) ");
        return end.Success ? source.Substring(start.Index, end.Index + 1) : source[start.Index..];
    }

    private static void AssertOrder(string text, string first, string then)
    {
        var a = text.IndexOf(first, StringComparison.Ordinal);
        Assert.True(a >= 0, $"Missing: {first}");
        var b = text.IndexOf(then, a + first.Length, StringComparison.Ordinal);
        Assert.True(b >= 0, $"Missing after '{first}': {then}");
    }
}
