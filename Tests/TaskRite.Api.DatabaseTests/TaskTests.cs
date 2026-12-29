using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Tasks;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

/// <summary>Writing, reading and ordering tasks.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class TaskTests(TestDatabase test)
{
    private readonly TaskServices _tasks = new(test.Configuration);

    [Fact]
    public async Task A_task_is_created_changed_and_deleted_with_its_history()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var member = await test.Data.NewMemberAsync(product.Id);
        var sprintId = await _tasks.CreateSprintAsync(product);
        var taskId = await _tasks.CreateTaskAsync(product, "Şema işi", request =>
        {
            request.Description = "İlk açıklama";
            request.DueDate = "2030-05-17";
            request.Tags = ["veri", "sql"];
            request.AssigneeId = member;
            request.SprintIds = [sprintId];
            request.StoryPoints = 3;
        });

        var created = Ok(await _tasks.Details.GetTaskAsync(taskId, user));
        Assert.Equal(("Şema işi", "İlk açıklama", new DateTime(2030, 5, 17), 3), (created.Title, created.Description, created.DueDate, created.StoryPoints));
        Assert.Equal(("Ada Lovelace", member, "USER"), (created.Assignee, created.AssigneeUserId, created.AssigneeType));
        Assert.Equal([sprintId], created.SprintIds);
        Assert.Contains("TaskCreated", _tasks.Events.Names);

        Ok(await _tasks.Commands.UpdateTaskAsync(taskId, new UpdateTaskRequest
        {
            Title = "Yeni başlık",
            Description = "Yeni",
            ProductColumnId = product.DoneColumnId,
            Priority = "high",
            DueDate = "2031-01-02T00:00:00",
            Tags = ["sql"],
            StoryPoints = 8
        }, user));

        var updated = Ok(await _tasks.Details.GetTaskAsync(taskId, user));
        Assert.Equal(("Yeni başlık", "high", new DateTime(2031, 1, 2), 8), (updated.Title, updated.Priority, updated.DueDate, updated.StoryPoints));
        Assert.Null(updated.AssigneeUserId);
        var history = Ok(await _tasks.History.GetHistoryAsync(taskId, user));
        Assert.Contains(history, entry => entry.FieldChanged == "Title" && entry.OldValue == "Şema işi" && entry.NewValue == "Yeni başlık");
        Assert.Contains(history, entry => entry.ActionType == "Task Created");

        Assert.Equal(OperationErrorType.Forbidden, (await _tasks.Commands.DeleteTaskAsync(taskId, member)).ErrorType);
        Ok(await _tasks.Commands.DeleteTaskAsync(taskId, user));
        Assert.Equal(OperationErrorType.NotFound, (await _tasks.Details.GetTaskAsync(taskId, user)).ErrorType);
    }

    [Fact]
    public async Task An_update_replaces_the_sprints_at_the_expected_revision()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var (a, b) = (await _tasks.CreateSprintAsync(product, "A"), await _tasks.CreateSprintAsync(product, "B"));
        var taskId = await _tasks.CreateTaskAsync(product, "task", request => request.SprintIds = [a]);
        UpdateTaskRequest Update(long? revision, params int[] sprints) => new()
        {
            Title = "task",
            ProductColumnId = product.TodoColumnId,
            Priority = "medium",
            SprintIds = [.. sprints],
            ExpectedSprintRevision = revision
        };

        Ok(await _tasks.Commands.UpdateTaskAsync(taskId, Update(0, a, b), user));
        Assert.Equal([a, b], Ok(await _tasks.Details.GetTaskAsync(taskId, user)).SprintIds.Order());
        Assert.False((await _tasks.Commands.UpdateTaskAsync(taskId, Update(0, a), user)).Succeeded);
        Assert.False((await _tasks.Commands.UpdateTaskAsync(taskId, Update(null, a), user)).Succeeded);
        Ok(await _tasks.Commands.UpdateTaskAsync(taskId, Update(1), user));
        Assert.Empty(Ok(await _tasks.Details.GetTaskAsync(taskId, user)).SprintIds);
        Assert.Contains(Ok(await _tasks.History.GetHistoryAsync(taskId, user)), entry => entry.FieldChanged == "Sprint" && entry.NewValue == "A, B");

        Ok(await _tasks.SprintAssignments.UpdateTaskSprintAsync(taskId, user, new() { SprintId = b, ExpectedSprintRevision = 2 }));
        Assert.Equal([b], Ok(await _tasks.Details.GetTaskAsync(taskId, user)).SprintIds);
    }

    [Fact]
    public async Task A_branch_is_linked_only_with_a_GitLab_connection()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var taskId = await _tasks.CreateTaskAsync(product, "task");
        var second = await _tasks.CreateTaskAsync(product, "second");
        var update = new UpdateTaskRequest { Title = "task", ProductColumnId = product.TodoColumnId, Priority = "medium", BranchName = "feature/x" };
        Assert.Equal(OperationErrorType.Validation, (await _tasks.Commands.UpdateTaskAsync(taskId, update, user)).ErrorType);

        var configId = await test.Data.InsertAsync("""
            INSERT INTO dbo.Product_Git_Integrations (ProductId, Provider, BaseUrl, ProjectId, PersonalAccessToken, TokenProtectionVersion, IsActive)
            VALUES (@Id, 'gitlab', 'https://gitlab.example.test', '1', 'enc:v3:test', 3, 1)
            """, new { product.Id });
        Ok(await _tasks.Commands.UpdateTaskAsync(taskId, update, user));
        Assert.Equal("feature/x", Ok(await _tasks.Details.GetTaskAsync(taskId, user)).BranchName);

        var development = new TaskDevelopmentService(
            test.Configuration,
            GitLabStub.Of<IGitLabBranchClient>(),
            GitLabStub.Of<IGitLabPermissionService>(),
            NullLogger<TaskDevelopmentService>.Instance);
        var created = Ok(await development.CreateBranchAsync(new() { TaskId = second, GitLabConfigId = configId }, user));
        Assert.Equal(("feature/from-gitlab", "abc123", true), (created.BranchName, created.BranchStartSha, created.RemoteBranchCreated));
        Assert.False(Ok(await development.CreateBranchAsync(new() { TaskId = second, GitLabConfigId = configId }, user)).RemoteBranchCreated);
        Assert.Equal("since abc123", Assert.Single(Ok(await development.GetGitCommitsAsync(second, user))).Message);
        Assert.Contains(Ok(await _tasks.History.GetHistoryAsync(second, user)), entry => entry.NewValue == "feature/from-gitlab");
    }

    [Fact]
    public async Task References_outside_the_product_are_refused()
    {
        var product = await test.Data.ProductAsync();
        var other = await test.Data.ProductAsync();
        var foreignSprint = await _tasks.CreateSprintAsync(other);

        async Task<OperationErrorType> CreateAsync(Action<CreateTaskRequest> change)
        {
            var request = new CreateTaskRequest { ProductId = product.Id, Title = "task", ProductColumnId = product.TodoColumnId };
            change(request);
            return (await _tasks.Commands.CreateTaskAsync(request, product.OwnerUserId)).ErrorType;
        }

        Assert.Equal(OperationErrorType.Validation, await CreateAsync(request => request.ProductColumnId = other.TodoColumnId));
        Assert.Equal(OperationErrorType.Validation, await CreateAsync(request => request.SprintIds = [foreignSprint]));
        Assert.Equal(OperationErrorType.Validation, await CreateAsync(request => request.AssigneeId = other.OwnerUserId));
        Assert.Equal(OperationErrorType.Validation, await CreateAsync(request => request.ParentTaskId = int.MaxValue));
        Assert.Equal(OperationErrorType.None, await CreateAsync(_ => { }));
    }

    [Fact]
    public async Task Column_and_assignee_change_on_their_own()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await _tasks.CreateTaskAsync(product, "task");
        var user = product.OwnerUserId;

        Ok(await _tasks.Fields.UpdateColumnAsync(taskId, user, new() { ProductColumnId = product.DoneColumnId }));
        Ok(await _tasks.Fields.UpdateAssigneeAsync(taskId, user, new() { AssigneeId = member }));
        var task = Ok(await _tasks.Details.GetTaskAsync(taskId, user));
        Assert.Equal((product.DoneColumnId, member), (task.ProductColumnId, task.AssigneeUserId));

        var principalId = await test.Data.ScalarAsync<int>("SELECT ID FROM dbo.Principals WHERE User_ID=@user", new { user });
        Ok(await _tasks.Fields.UpdateAssigneeAsync(taskId, user, new() { AssigneePrincipalId = principalId }));
        Assert.Equal(user, Ok(await _tasks.Details.GetTaskAsync(taskId, user)).AssigneeUserId);
        Ok(await _tasks.Fields.UpdateAssigneeAsync(taskId, user, new()));
        Assert.Null(Ok(await _tasks.Details.GetTaskAsync(taskId, user)).AssigneeUserId);

        var stranger = await test.Data.UserAsync();
        Assert.False((await _tasks.Fields.UpdateAssigneeAsync(taskId, user, new() { AssigneeId = stranger })).Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, (await _tasks.Fields.UpdateColumnAsync(taskId, stranger, new() { ProductColumnId = product.TodoColumnId })).ErrorType);
        Assert.False((await _tasks.Fields.UpdateColumnAsync(taskId, user, new() { ProductColumnId = (await test.Data.ProductAsync()).TodoColumnId })).Succeeded);
    }

    [Fact]
    public async Task A_task_never_ends_up_under_an_epic_that_changes_its_type()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        for (var round = 0; round < 15; round++)
        {
            var epic = await _tasks.CreateTaskAsync(product, "epic", request => request.TaskType = "epic");
            var child = await _tasks.CreateTaskAsync(product, "child");
            await Task.WhenAll(
                Task.Run(() => _tasks.Planning.UpdatePlanningAsync(epic, user, new() { TaskType = "story" })),
                Task.Run(() => _tasks.Planning.UpdatePlanningAsync(child, user, new() { TaskType = "task", ParentTaskId = epic })),
                Task.Run(() => _tasks.Commands.CreateTaskAsync(
                    new() { ProductId = product.Id, Title = "new", ProductColumnId = product.TodoColumnId, Priority = "low", ParentTaskId = epic }, user)));
        }

        Assert.Equal(0, await test.Data.ScalarAsync<int>("""
            SELECT CAST(COUNT(*) AS int) FROM dbo.Tasks child JOIN dbo.Tasks parent ON parent.Id=child.ParentTaskId
            WHERE child.ProductId=@Id AND parent.TaskType<>'epic'
            """, new { product.Id }));
    }

    [Fact]
    public async Task Planning_data_and_epics()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var epic = await _tasks.CreateTaskAsync(product, "epic", request => request.TaskType = "epic");
        var taskId = await _tasks.CreateTaskAsync(product, "story");

        var planned = Ok(await _tasks.Planning.UpdatePlanningAsync(taskId, user,
            new() { TaskType = "story", ParentTaskId = epic, AcceptanceCriteria = "Çalışır", OriginalEstimateMinutes = 90, RemainingEstimateMinutes = 30 }));

        Assert.Equal(
            ("story", epic, "Çalışır", 90, 30),
            (planned.TaskType, planned.ParentTaskId, planned.AcceptanceCriteria, planned.OriginalEstimateMinutes, planned.RemainingEstimateMinutes));
        Assert.Equal("epic", planned.ParentTaskTitle);
        // An epic with tasks stays one, and a task that is no epic cannot be a parent.
        Assert.False((await _tasks.Planning.UpdatePlanningAsync(epic, user, new() { TaskType = "task" })).Succeeded);
        Assert.False(
            (await _tasks.Planning.UpdatePlanningAsync(taskId, user, new() { TaskType = "story", ParentTaskId = await _tasks.CreateTaskAsync(product, "plain") })).Succeeded);

        Assert.Equal(4, Ok(await _tasks.Planning.UpdateWipLimitAsync(product.TodoColumnId, user, new() { WipLimit = 4 })).WipLimit);
        Assert.Equal(OperationErrorType.NotFound, (await _tasks.Planning.UpdateWipLimitAsync(int.MaxValue, user, new())).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await _tasks.Planning.UpdateWipLimitAsync(product.TodoColumnId, await test.Data.UserAsync(), new())).ErrorType);
    }

    [Fact]
    public async Task Lists_summaries_and_search_agree()
    {
        var product = await test.Data.ProductAsync();
        // The search takes at least two characters, so the ids below need two digits.
        var other = await test.Data.ProductAsync();
        for (var i = 0; i < 10; i++)
            await test.Data.TaskAsync(other);
        var user = product.OwnerUserId;
        var sprintId = await _tasks.CreateSprintAsync(product);
        var inSprint = await _tasks.CreateTaskAsync(product, "Rapor 100% hazır", request =>
        {
            request.SprintIds = [sprintId];
            request.AssigneeId = user;
        });
        var backlog = await _tasks.CreateTaskAsync(product, "Rapor taslağı", request => request.BacklogOrder = 2);
        var hidden = await _tasks.CreateTaskAsync(product, "deleted");
        Ok(await _tasks.Commands.DeleteTaskAsync(hidden, user));
        Ok(await _tasks.Sprints.ActivateSprintAsync(sprintId, user));

        Assert.Equal([inSprint, backlog], Ok(await _tasks.Lists.GetTasksAsync(product.Id, false, user)).Select(task => task.Id).Order());
        Assert.Equal([inSprint], Ok(await _tasks.Lists.GetTasksAsync(product.Id, true, user)).Select(task => task.Id));

        Assert.Equal([inSprint, backlog], Ok(await _tasks.Lists.SearchTasksAsync(product.Id, "rapor", 10, user)).Select(task => task.Id).Order());
        Assert.Equal([inSprint], Ok(await _tasks.Lists.SearchTasksAsync(product.Id, "100%", 10, user)).Select(task => task.Id));
        Assert.Contains(backlog, Ok(await _tasks.Lists.SearchTasksAsync(product.Id, backlog.ToString(), 10, user)).Select(task => task.Id));
        Assert.Single(Ok(await _tasks.Lists.SearchTasksAsync(product.Id, "rapor", 1, user)));

        var page = Ok(await _tasks.Lists.GetTasksBySprintAsync(sprintId, product.Id, 1, 10, user));
        Assert.Equal((inSprint, 1), (Assert.Single(page.Items).Id, page.TotalCount));
        Assert.Equal(backlog, Assert.Single(Ok(await _tasks.Lists.GetTasksBySprintAsync(0, product.Id, 1, 10, user)).Items).Id);

        var all = Ok(await _tasks.Lists.GetSummaryAsync(product.Id, false, null, 1, 1, user));
        Assert.Equal((1, 2), (all.Items.Count, all.TotalCount));
        Assert.Equal(inSprint, Assert.Single(Ok(await _tasks.Lists.GetSummaryAsync(product.Id, true, null, 1, 10, user)).Items).Id);
        Assert.Equal(inSprint, Assert.Single(Ok(await _tasks.Lists.GetSummaryAsync(product.Id, false, sprintId, 1, 10, user)).Items).Id);
        Assert.Equal(backlog, Assert.Single(Ok(await _tasks.Lists.GetSummaryAsync(product.Id, false, 0, 1, 10, user)).Items).Id);
        Assert.Equal(OperationErrorType.Forbidden, (await _tasks.Lists.GetTasksAsync(product.Id, false, await test.Data.UserAsync())).ErrorType);
    }

    [Fact]
    public async Task Reordering_stores_the_ranks_and_the_last_writer_wins()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var ids = new List<int>();
        for (var i = 0; i < 4; i++)
            ids.Add(await _tasks.CreateTaskAsync(product, "task " + i));
        Task<OperationResult<TaskOrderChangedDto>> ReorderAsync(IEnumerable<int> order, string scope) => Task.Run(() =>
            _tasks.Ordering.ReorderAsync(user, new() { ProductId = product.Id, Scope = scope, TaskIds = order.ToList() }));

        var reversed = ids.AsEnumerable().Reverse().ToList();
        Ok(await ReorderAsync(ids, "backlog"));
        Ok(await ReorderAsync(reversed, "backlog"));
        Ok(await ReorderAsync(ids, "board"));
        var tasks = Ok(await _tasks.Lists.GetTasksAsync(product.Id, false, user));
        Assert.Equal(reversed, tasks.OrderBy(task => task.BacklogRank).Select(task => task.Id));
        Assert.Equal(ids, tasks.OrderBy(task => task.BoardRank).Select(task => task.Id));

        // Opposite orders at once: neither deadlocks nor mixes with the other.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => ReorderAsync(i % 2 == 0 ? ids : reversed, "board")));
        Assert.All(results, result => Ok(result));
        var final = Ok(await _tasks.Lists.GetTasksAsync(product.Id, false, user)).OrderBy(task => task.BoardRank).Select(task => task.Id).ToList();
        Assert.True(final.SequenceEqual(ids) || final.SequenceEqual(reversed));

        var foreign = await test.Data.TaskAsync(await test.Data.ProductAsync());
        Assert.False((await ReorderAsync([ids[0], foreign], "board")).Succeeded);
    }

    [Fact]
    public async Task Members_and_agents_can_be_assigned()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var left = await test.Data.NewMemberAsync(product.Id);
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@left", new { product.Id, left });

        var users = Ok(await _tasks.Metadata.GetAssignableAssigneesAsync(product.Id, member)).Users;

        Assert.Contains(users, user => user.UserId == member);
        Assert.Contains(users, user => user.UserId == product.OwnerUserId);
        Assert.DoesNotContain(users, user => user.UserId == left);
    }

    [Fact]
    public async Task A_member_who_is_being_removed_is_not_assigned()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await _tasks.CreateTaskAsync(product, "task");

        var result = await test.WaitsForAsync(
            (connection, tx) => connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Id AND User_ID=@member", new { product.Id, member }, tx),
            () => _tasks.Fields.UpdateAssigneeAsync(taskId, product.OwnerUserId, new() { AssigneeId = member }));

        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Null(Ok(await _tasks.Details.GetTaskAsync(taskId, product.OwnerUserId)).AssigneeId);
    }

    [Fact]
    public async Task Permissions_follow_role_and_assignment()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await _tasks.CreateTaskAsync(product, "task");

        Assert.True(Ok(await _tasks.Permissions.GetTaskAsync(taskId, product.OwnerUserId)).CanDelete);
        Assert.False(Ok(await _tasks.Permissions.GetTaskAsync(taskId, member)).CanDelete);
        Assert.True(Ok(await _tasks.Permissions.GetProductAsync(product.Id, product.OwnerUserId)).CanManageSprints);
    }

    // Whatever the time is now, one of the last two is on another day than Istanbul.
    [Theory]
    [InlineData("Europe/Istanbul")]
    [InlineData("Pacific/Kiritimati")]
    [InlineData("Pacific/Pago_Pago")]
    public async Task Due_reminders_are_claimed_once(string timeZone)
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var zone = InstallationTimeZone.Find(timeZone)!;
        var today = zone.Now.Date;
        var dueToday = await _tasks.CreateTaskAsync(product, "today", request => request.DueDate = today.ToString("yyyy-MM-dd"));
        var dueTomorrow = await _tasks.CreateTaskAsync(product, "tomorrow", request => request.DueDate = today.AddDays(1).ToString("yyyy-MM-dd"));
        var finished = await _tasks.CreateTaskAsync(product, "finished", request =>
        {
            request.DueDate = today.ToString("yyyy-MM-dd");
            request.ProductColumnId = product.DoneColumnId;
        });
        await using var connection = await test.OpenAsync();
        await TaskDueDateReminderStore.EnsureLogAsync(connection, default);
        await TaskDueDateReminderStore.EnsureLogAsync(connection, default);

        var due = await TaskDueDateReminderStore.FindDueAsync(connection, zone, default);
        Assert.Equal("due_today", due.Single(reminder => reminder.TaskId == dueToday).ReminderType);
        Assert.Equal("due_tomorrow", due.Single(reminder => reminder.TaskId == dueTomorrow).ReminderType);
        Assert.DoesNotContain(due, reminder => reminder.TaskId == finished);
        Assert.Equal(new[] { product.OwnerUserId, member }.Order(), (await TaskDueDateReminderStore.GetRecipientUserIdsAsync(connection, dueToday, product.Id, default)).Order());

        var mine = due.Single(reminder => reminder.TaskId == dueToday);
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var worker = await test.OpenAsync();
            return await TaskDueDateReminderStore.TryClaimAsync(worker, mine, default);
        })));
        Assert.Single(claims, claimed => claimed);
        Assert.DoesNotContain(await TaskDueDateReminderStore.FindDueAsync(connection, zone, default), reminder => reminder.TaskId == dueToday);

        await TaskDueDateReminderStore.ReleaseClaimAsync(connection, mine, default);
        Assert.True(await TaskDueDateReminderStore.TryClaimAsync(connection, mine, default));
    }

    [Fact]
    public async Task Creating_branches_is_unavailable_without_its_tables()
    {
        await using var connection = await test.OpenAsync();
        Assert.False(await TaskBranchSchema.IsOperationTableReadyAsync(connection));
        Assert.False(await TaskBranchSchema.AreRecoveryTablesReadyAsync(connection));
    }

    /// <summary>A GitLab that allows everything and creates the branch "feature/from-gitlab".</summary>
    private class GitLabStub : DispatchProxy
    {
        public static T Of<T>() where T : class => Create<T, GitLabStub>();

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IGitLabPermissionService.AuthorizeAsync) => Task.FromResult(OperationResult.Success()),
            nameof(IGitLabBranchClient.CreateBranchIfConfiguredAsync) => Task.FromResult<GitLabBranchCreateResult?>(
                new() { Success = true, RemoteBranchCreated = true, BranchName = "feature/from-gitlab", StartSha = "abc123" }),
            nameof(IGitLabBranchClient.GetBranchCommitsSinceAsync) => Task.FromResult(new List<TaskGitCommitDto> { new() { Message = "since " + args![2] } }),
            _ => throw new NotSupportedException(method.Name)
        };
    }
}
