using TaskRite.Api.Application.TimeEntries.Models;
using TaskRite.Api.Infrastructure.TimeEntries;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class TimeEntryTests(TestDatabase test)
{
    [Fact]
    public async Task Member_creates_reads_changes_and_deletes_an_entry()
    {
        var repository = new TimeEntryRepository(test.Configuration);
        var product = await test.Data.ProductAsync();
        var userId = await test.Data.NewMemberAsync(product.Id);
        var taskId = await test.Data.TaskAsync(product);
        var day = new DateTime(2026, 5, 4);

        Assert.True(await repository.HasProductAccessAsync(product.Id, userId));
        Assert.Equal("Ada Lovelace", await repository.GetDeveloperFullNameAsync(userId));

        var id = await repository.CreateTimeEntryAsync(new TimeEntryCreateData
        {
            ProductId = product.Id,
            Project = "API",
            Task = "Porting",
            Category = "development",
            Hours = 1.5m,
            Date = day,
            Notes = "ığüşöç",
            Developer = "Ada Lovelace",
            DeveloperId = userId,
            StartTime = new TimeSpan(9, 0, 0),
            EndTime = new TimeSpan(10, 30, 0),
            CreatedBy = userId,
            TaskId = taskId
        });
        Assert.True(id > 0);
        Assert.Equal(new(product.Id, userId, userId, true), await repository.GetOwnershipAsync(id));

        var entry = Assert.Single(await repository.GetTimeEntriesAsync(product.Id, day, day, taskId, userId));
        Assert.Equal((1.5m, "2026-05-04", "ığüşöç", "Ada Lovelace", "09:00", "10:30"), (entry.hours, entry.date, entry.notes, entry.developer, entry.startTime, entry.endTime));

        var change = new TimeEntryUpdateData { Project = "API", Task = "Porting", Category = "review", Hours = 2, Date = day, Notes = "" };
        Assert.False(await repository.UpdateTimeEntryAsync(id, change, product.OwnerUserId, product.Id));
        Assert.True(await repository.UpdateTimeEntryAsync(id, change, userId, product.Id));
        Assert.Equal("review", Assert.Single(await repository.GetTimeEntriesAsync(product.Id, day, day, null, null)).category);

        Assert.True(await repository.DeleteTimeEntryAsync(id, userId, product.Id));
        Assert.False((await repository.GetOwnershipAsync(id)).Exists);
    }

    [Fact]
    public async Task Outsider_cannot_create_an_entry()
    {
        var product = await test.Data.ProductAsync();
        var outsider = await test.Data.UserAsync();
        Assert.Equal(0, await new TimeEntryRepository(test.Configuration).CreateTimeEntryAsync(new TimeEntryCreateData
        {
            ProductId = product.Id,
            Project = "",
            Task = "",
            Category = "development",
            Hours = 1,
            Date = DateTime.Today,
            Notes = "",
            Developer = "",
            DeveloperId = outsider,
            CreatedBy = outsider
        }));
    }
}
