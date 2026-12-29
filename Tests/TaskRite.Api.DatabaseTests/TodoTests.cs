using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Todos.Models;
using TaskRite.Api.Infrastructure.Todos;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class TodoTests(TestDatabase test)
{
    private readonly TodoRepository _todos = new(test.Configuration);

    [Fact]
    public async Task Todo_is_created_changed_and_deleted_by_its_owner_only()
    {
        var user = await test.Data.UserAsync();
        var stranger = await test.Data.UserAsync();
        var profile = (await _todos.GetUserProfileAsync(user))!;
        Assert.Equal(("Ada", "Lovelace"), (profile.Name, profile.Surname));
        Assert.Null(await _todos.GetUserProfileAsync(-1));
        var due = new DateTime(2026, 5, 4, 9, 30, 0);

        var id = await _todos.CreateAsync(user, new() { Title = "Süt al", Description = "2 l", Tags = "ev" }, profile.Id, due);
        var todo = (await _todos.GetByIdAsync(id, user))!;
        Assert.Equal(("Süt al", "2 l", "medium", "todo", "ev", "Ada Lovelace", due, null, null),
            (todo.Title, todo.Description, todo.Priority, todo.Status, todo.Tags, todo.Assignee, todo.DueDate, todo.CompletedAt, todo.UpdatedAt));
        AssertNow(todo.CreatedAt);
        Assert.True(await _todos.ExistsForUserAsync(id, user));
        Assert.False(await _todos.ExistsForUserAsync(id, stranger));
        Assert.Null(await _todos.GetByIdAsync(id, stranger));

        var change = new UpdateTodoRequestModel { Title = "Süt", Priority = "high", Status = "DONE" };
        Assert.False(await _todos.UpdateAsync(id, stranger, change, null));
        Assert.True(await _todos.UpdateAsync(id, user, change, null));
        var done = (await _todos.GetByIdAsync(id, user))!;
        Assert.Equal(("Süt", null, "high", null), (done.Title, done.Description, done.Priority, done.DueDate));
        AssertNow(done.CompletedAt!.Value);
        // Saving a finished todo again keeps the time it was finished.
        await test.Data.ExecuteAsync("UPDATE dbo.UserTodos SET CompletedAt = @due WHERE Id = @id", new { due, id });
        await _todos.UpdateAsync(id, user, change, null);
        Assert.Equal(due, (await _todos.GetByIdAsync(id, user))!.CompletedAt);
        change.Status = "todo";
        await _todos.UpdateAsync(id, user, change, null);
        Assert.Null((await _todos.GetByIdAsync(id, user))!.CompletedAt);

        Assert.True(await _todos.UpdateContentAsync(id, user, new() { Title = "Ekmek", Description = "1" }));
        Assert.False(await _todos.UpdateContentAsync(id, stranger, new() { Title = "x" }));
        Assert.Equal("Ekmek", Assert.Single(await _todos.ListAsync(user)).Title);
        Assert.NotNull((await _todos.GetByIdAsync(await _todos.CreateAsync(user, new() { Title = "ready", Status = "done" }, null, null), user))!.CompletedAt);

        Assert.False(await _todos.DeleteAsync(id, stranger));
        Assert.True(await _todos.DeleteAsync(id, user));
        Assert.False(await _todos.DeleteAsync(id, user));
        Assert.Equal("ready", Assert.Single(await _todos.ListAsync(user)).Title);
        Assert.True(await _todos.IsValidStatusAsync("in-progress"));
        Assert.False(await _todos.IsValidStatusAsync("unknown"));
    }

    [Fact]
    public async Task Search_takes_the_term_literally_and_puts_titles_first()
    {
        var user = await test.Data.UserAsync();
        async Task AddAsync(string title, string? description = null, string? tags = null)
            => await _todos.CreateAsync(user, new() { Title = title, Description = description, Tags = tags }, null, null);
        await AddAsync("Report 100% [draft]!");
        await AddAsync("Other", "see C:\\temp_x and REPORT");
        await AddAsync("Third", null, "report");
        await AddAsync("Unrelated");

        async Task<List<string>> FindAsync(string term, int limit = 10) => [.. (await _todos.SearchAsync(user, term, limit)).Select(item => item.Title)];
        var found = await FindAsync("report");
        Assert.Equal(3, found.Count);
        Assert.Equal("Report 100% [draft]!", found[0]);
        Assert.Equal(["Report 100% [draft]!"], await FindAsync("report", 1));
        Assert.Equal(["Report 100% [draft]!"], await FindAsync("0% [DRAFT]!"));
        Assert.Equal(["Other"], await FindAsync("c:\\TEMP_"));
        Assert.Empty(await FindAsync("r_port"));
        Assert.Empty(await _todos.SearchAsync(await test.Data.UserAsync(), "report", 10));
    }

    [Fact]
    public async Task Checklist_belongs_to_the_owner_of_the_todo()
    {
        var user = await test.Data.UserAsync();
        var stranger = await test.Data.UserAsync();
        var id = await _todos.CreateAsync(user, new() { Title = "list" }, null, null);
        var first = await _todos.CreateSubTaskAsync(id, user, "first");
        var second = await _todos.CreateSubTaskAsync(id, user, "second");
        Assert.True(first > 0 && second > first);
        Assert.Equal(0, await _todos.CreateSubTaskAsync(id, stranger, "no"));

        Assert.False(await _todos.UpdateSubTaskAsync(id, first, stranger, true));
        Assert.True(await _todos.UpdateSubTaskAsync(id, first, user, true));
        Assert.Equal([("first", true), ("second", false)], (await _todos.ListSubTasksAsync(id, user)).Select(item => (item.Title, item.IsCompleted)));
        Assert.Empty(await _todos.ListSubTasksAsync(id, stranger));
        var step = (await _todos.GetSubTaskAsync(id, first, user))!;
        Assert.Equal((first, id), (step.Id, step.TodoId));
        AssertNow(step.CreatedAt);
        Assert.Null(await _todos.GetSubTaskAsync(id, first, stranger));
        var todo = Assert.Single(await _todos.ListAsync(user));
        Assert.Equal((2, 1), (todo.ChecklistTotal, todo.ChecklistCompleted));

        Assert.False(await _todos.DeleteSubTaskAsync(id, first, stranger));
        Assert.True(await _todos.DeleteSubTaskAsync(id, first, user));
        todo = (await _todos.GetByIdAsync(id, user))!;
        Assert.Equal((1, 0), (todo.ChecklistTotal, todo.ChecklistCompleted));
        await _todos.DeleteAsync(id, user);
        Assert.Equal(0, await _todos.CreateSubTaskAsync(id, user, "too late"));
        Assert.False(await _todos.UpdateSubTaskAsync(id, second, user, true));
        Assert.False(await _todos.DeleteSubTaskAsync(id, second, user));
    }

    private static void AssertNow(DateTime turkishTime) => Assert.InRange(turkishTime, TurkeyTime.Now.AddMinutes(-2), TurkeyTime.Now.AddMinutes(2));
}
