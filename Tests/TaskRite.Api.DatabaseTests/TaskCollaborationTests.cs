using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using static TaskRite.Api.DatabaseTests.TaskServices;

namespace TaskRite.Api.DatabaseTests;

/// <summary>What people add to tasks: links, watchers, saved views, comments, files, notes and subtasks.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class TaskCollaborationTests(TestDatabase test)
{
    private readonly TaskServices _tasks = new(test.Configuration);

    [Fact]
    public async Task Dependencies_never_form_a_circle()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var (a, b, c) = (await _tasks.CreateTaskAsync(product, "a"), await _tasks.CreateTaskAsync(product, "b"), await _tasks.CreateTaskAsync(product, "c"));

        Ok(await _tasks.Links.AddDependencyAsync(b, user, new() { BlockingTaskId = a }));
        Ok(await _tasks.Links.AddDependencyAsync(c, user, new() { BlockingTaskId = b }));
        Assert.False((await _tasks.Links.AddDependencyAsync(a, user, new() { BlockingTaskId = c })).Succeeded);

        var links = Ok(await _tasks.Links.GetDependenciesAsync(b, user));
        Assert.Equal((a, c), (Assert.Single(links.BlockedBy).Id, Assert.Single(links.Blocks).Id));
        Assert.Equal(1, Ok(await _tasks.Details.GetTaskAsync(b, user)).OpenBlockerCount);
        Assert.Empty(Ok(await _tasks.Links.RemoveDependencyAsync(b, a, user)).BlockedBy);
        Ok(await _tasks.Links.AddDependencyAsync(a, user, new() { BlockingTaskId = c }));
    }

    [Fact]
    public async Task Parallel_dependencies_cannot_close_a_circle()
    {
        var product = await test.Data.ProductAsync();
        var ids = new List<int>();
        for (var i = 0; i < 4; i++)
            ids.Add(await _tasks.CreateTaskAsync(product, "task " + i));

        // 0 blocks 1, 1 blocks 2, 2 blocks 3 and 3 blocks 0: no two of these change the same rows.
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() =>
            _tasks.Links.AddDependencyAsync(ids[(i + 1) % 4], product.OwnerUserId, new() { BlockingTaskId = ids[i] }))));

        Assert.Equal(3, results.Count(result => result.Succeeded));
    }

    [Fact]
    public async Task A_relation_is_stored_once_for_both_sides()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var (a, b) = (await _tasks.CreateTaskAsync(product, "a"), await _tasks.CreateTaskAsync(product, "b"));

        var results = await Task.WhenAll(new[] { (a, b), (b, a), (a, b), (b, a) }.Select(pair => Task.Run(() =>
            _tasks.Links.AddRelationAsync(pair.Item1, user, new() { RelatedTaskId = pair.Item2 }))));

        Assert.Contains(results, result => result.Succeeded);
        Assert.Equal(b, Assert.Single(Ok(await _tasks.Links.GetDependenciesAsync(a, user)).RelatesTo).Id);
        Assert.Equal(a, Assert.Single(Ok(await _tasks.Links.GetDependenciesAsync(b, user)).RelatesTo).Id);
        Assert.Empty(Ok(await _tasks.Links.RemoveRelationAsync(b, a, user)).RelatesTo);
    }

    [Fact]
    public async Task Watching_is_idempotent()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var taskId = await _tasks.CreateTaskAsync(product, "task");

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _tasks.Watchers.SetWatchingAsync(taskId, member, true))));
        var watchers = Ok(await _tasks.Watchers.GetWatchersAsync(taskId, member));
        Assert.True(watchers.IsWatching);
        Assert.Single(watchers.Watchers, watcher => watcher.UserId == member);

        Assert.False(Ok(await _tasks.Watchers.SetWatchingAsync(taskId, member, false)).IsWatching);
    }

    [Fact]
    public async Task Saved_views_belong_to_their_owner_and_keep_their_limit()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var user = product.OwnerUserId;
        CreateTaskSavedViewRequest View(string name, string query = "?group=status", bool shared = false)
            => new() { ProductId = product.Id, Scope = "board", Name = name, Query = query, IsShared = shared };

        // The same new name at once: one view, not an error for the second.
        Assert.All(
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => _tasks.SavedViews.CreateAsync(View("Mine", "?priority=p" + i, shared: true), user)))),
            result => Ok(result));
        var mine = Assert.Single(Ok(await _tasks.SavedViews.ListAsync(product.Id, "board", user)).Views);
        Assert.True(mine.IsMine);
        var shared = Assert.Single(Ok(await _tasks.SavedViews.ListAsync(product.Id, "board", member)).Views);
        Assert.Equal((false, "Ada Lovelace"), (shared.IsMine, shared.OwnerName));
        Assert.Equal(OperationErrorType.NotFound, (await _tasks.SavedViews.DeleteAsync(mine.Id, member)).ErrorType);
        Assert.Empty(Ok(await _tasks.SavedViews.DeleteAsync(mine.Id, user)).Views);

        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(() => _tasks.SavedViews.CreateAsync(View("View " + i), user))));
        var stored = Ok(await _tasks.SavedViews.ListAsync(product.Id, "board", user)).Views.Count;
        Assert.Equal(results.Count(result => result.Succeeded), stored);
        Assert.Contains(results, result => result.ErrorType == OperationErrorType.Validation);
    }

    [Fact]
    public async Task Comments_files_and_notes()
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.NewMemberAsync(product.Id);
        var user = product.OwnerUserId;
        var taskId = await _tasks.CreateTaskAsync(product, "task", request => request.AssigneeId = member);

        var comment = Ok(await _tasks.Comments.AddCommentAsync(taskId, member, new() { Text = "Bakıyorum" }));
        Assert.Equal(("Bakıyorum", member), (comment.Text, comment.AuthorUserId));
        var file = Ok(await _tasks.Attachments.AddAttachmentAsync(taskId, member, new() { Name = "plan.pdf", Url = "/files/plan.pdf", Size = "12 KB" }));
        var task = Ok(await _tasks.Details.GetTaskAsync(taskId, user));
        Assert.Equal(comment.Id, Assert.Single(task.Comments).Id);
        Assert.Equal(file.Id, Assert.Single(task.Attachments).Id);

        Ok(await _tasks.Comments.DeleteCommentAsync(taskId, comment.Id, member));
        Ok(await _tasks.Attachments.DeleteAttachmentAsync(taskId, file.Id, member));
        task = Ok(await _tasks.Details.GetTaskAsync(taskId, user));
        Assert.Empty(task.Comments);
        Assert.Empty(task.Attachments);

        Assert.Equal("", Ok(await _tasks.Notes.GetNoteAsync(taskId, member)).Note);
        var first = Ok(await _tasks.Notes.SaveNoteAsync(taskId, member, new() { Note = "ilk" }));
        var second = Ok(await _tasks.Notes.SaveNoteAsync(taskId, member, new() { Note = "ikinci" }));
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("ikinci", Ok(await _tasks.Notes.GetNoteAsync(taskId, member)).Note);
    }

    [Fact]
    public async Task Parallel_first_notes_become_one()
    {
        var product = await test.Data.ProductAsync();
        for (var round = 0; round < 5; round++)
        {
            var taskId = await _tasks.CreateTaskAsync(product, "task");
            Assert.All(await Concurrency.TogetherAsync(6, index => _tasks.Notes.SaveNoteAsync(taskId, product.OwnerUserId, new() { Note = "n" + index })), result => Ok(result));
            Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskNotes WHERE TaskId=@taskId", new { taskId }));
        }
    }

    [Fact]
    public async Task Watching_waits_for_a_change_of_the_task_before_it_locks_anything_else()
    {
        var product = await test.Data.ProductAsync();
        var taskId = await _tasks.CreateTaskAsync(product, "task");
        var watcher = await test.Data.NewMemberAsync(product.Id);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Tasks SET Title=Title WHERE Id=@taskId", new { taskId }, transaction);
        var watching = Task.Run(() => _tasks.Watchers.SetWatchingAsync(taskId, watcher, true));
        Assert.NotSame(watching, await Task.WhenAny(watching, Task.Delay(400)));
        // The change of the task reads the watchers to notify them.
        await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskWatchers WHERE TaskId=@taskId", new { taskId }, transaction);
        await transaction.CommitAsync();
        Assert.True(Ok(await watching).IsWatching);
    }

    [Fact]
    public async Task Subtasks_are_completed_and_deleted()
    {
        var product = await test.Data.ProductAsync();
        var user = product.OwnerUserId;
        var taskId = await _tasks.CreateTaskAsync(product, "task");

        var id = Ok(await _tasks.SubTasks.CreateAsync(taskId, user, new() { Title = "adım", AssigneeId = user })).Id;
        Ok(await _tasks.SubTasks.UpdateAsync(taskId, id, user, new() { Title = "adım 1", IsCompleted = true, AssigneeId = user }));

        var step = Assert.Single(Ok(await _tasks.SubTasks.ListAsync(taskId, user)));
        Assert.Equal((id, "adım 1", true), (step.Id, step.Title, step.IsCompleted));
        Assert.NotNull(step.CompletedAt);
        Ok(await _tasks.SubTasks.DeleteAsync(taskId, id, user));
        Assert.Empty(Ok(await _tasks.SubTasks.ListAsync(taskId, user)));
    }
}
