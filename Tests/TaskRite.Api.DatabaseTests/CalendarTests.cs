using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Calendar;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class CalendarTests(TestDatabase test)
{
    private static readonly DateTime Start = TurkeyTime.Now.Date.AddDays(10).AddHours(14);
    private readonly CalendarRepository _calendar = new(test.Configuration);
    private readonly CalendarReminderRepository _reminders = new(test.Configuration);

    [Fact]
    public async Task Event_is_created_read_changed_and_deleted_with_its_notes()
    {
        var product = await test.Data.ProductAsync();
        var guest = await test.Data.NewMemberAsync(product.Id);
        var task = await test.Data.TaskAsync(product, "Linked");
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, 'Sales')", new { product.Id }, "ID");
        var request = Event(product.Id, guest);
        (
            request.DepartmentId,
            request.RelatedTaskId,
            request.Description,
            request.Priority,
            request.Status,
            request.AllDay) = (department, task, "Açıklama [x]", "High", "Planned", true);
        var id = await _calendar.CreateEventAsync(request, product.OwnerUserId);

        Assert.True(await _calendar.ProductExistsAsync(product.Id));
        Assert.True(await _calendar.EventExistsAsync(id));
        Assert.Equal(new CalendarEventSchedule(Start, 30), await _calendar.GetEventScheduleAsync(id));
        Assert.Equal(product.Id, await _calendar.GetEventProductIdAsync(id));
        Assert.True(await _calendar.RelatedTaskExistsAsync(product.Id, task));
        Assert.True(await _calendar.DepartmentExistsAsync(product.Id, department));
        Assert.True(await _calendar.CanUserEditEventAsync(id, product.OwnerUserId));
        Assert.False(await _calendar.CanUserEditEventAsync(id, guest));
        Assert.True(await _calendar.CanUserRespondInvitationAsync(id, guest));

        var first = await _calendar.AddNoteAsync(id, guest, "first");
        var second = await _calendar.AddNoteAsync(id, product.OwnerUserId, "second");
        await _calendar.UpdateNoteAsync(id, second, product.OwnerUserId, "changed");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _calendar.UpdateNoteAsync(id, first, product.OwnerUserId, "not mine"));

        var detail = (await _calendar.GetEventDetailAsync(id, product.OwnerUserId))!;
        Assert.Equal(
            (Start, Start.AddHours(1), "Ada Lovelace", "Linked", true, true, false, 1),
            (detail.StartDateTime, detail.EndDateTime, detail.OwnerName, detail.RelatedTaskTitle, detail.AllDay, detail.CanEdit, detail.IsInvited, detail.ParticipantCount));
        Assert.Equal((guest, "Ada Lovelace", "Pending"), (detail.Participants[0].UserId, detail.Participants[0].DisplayName, detail.Participants[0].InvitationStatus));
        Assert.Equal(["changed", "first"], detail.Notes.Select(note => note.Note));
        Assert.InRange(detail.Notes[0].CreatedAt, TurkeyTime.Now.AddMinutes(-2), TurkeyTime.Now.AddMinutes(2));
        Assert.Equal(30, Assert.Single(detail.Reminders).ReminderMinutes);
        Assert.Null(await _calendar.GetEventDetailAsync(0, guest));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _calendar.DeleteEventAsync(id, guest));
        await _calendar.DeleteEventAsync(id, product.OwnerUserId);
        Assert.False(await _calendar.EventExistsAsync(id));
        Assert.Equal(4, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.CalendarEventReminderDeliveries
            WHERE CalendarEventId = @id AND Status = 'Cancelled' AND IsDeleted = 1
            """, new { id }));
    }

    [Fact]
    public async Task Filters_find_events_and_tasks_of_the_period()
    {
        var product = await test.Data.ProductAsync();
        var owner = product.OwnerUserId;
        var request = Event(product.Id);
        (request.Title, request.Description, request.Priority, request.Status, request.EventType) = ("Müşteri [demo]", "100% C:\\temp", "High", "Planned", "Demo");
        var id = await _calendar.CreateEventAsync(request, owner);
        var task = await test.Data.TaskAsync(product, "Ship [demo] now", owner);
        await test.Data.ExecuteAsync("UPDATE dbo.Tasks SET DueDate = @Start, Priority = 'High', AssigneeId = @owner WHERE Id = @task", new { Start, owner, task });

        async Task<(bool Event, bool Task)> FoundAsync(Action<CalendarFilterDto> change)
        {
            var filter = new CalendarFilterDto { ProductId = product.Id, StartDate = Start.Date, EndDate = Start.Date };
            change(filter);
            return ((await _calendar.GetEventsAsync(filter, owner)).Any(item => item.Id == id), (await _calendar.GetTasksAsync(filter, owner)).Any(item => item.Id == task));
        }

        Assert.Equal((true, true), await FoundAsync(_ => { }));
        Assert.Equal((false, false), await FoundAsync(filter => (filter.StartDate, filter.EndDate) = (Start.Date.AddDays(-5), Start.Date.AddDays(-1))));
        Assert.Equal((false, false), await FoundAsync(filter => (filter.StartDate, filter.EndDate) = (Start.Date.AddDays(1), Start.Date.AddDays(5))));
        Assert.Equal((true, true), await FoundAsync(filter => filter.Search = "[DEMO]"));
        Assert.Equal((true, false), await FoundAsync(filter => filter.Search = "c:\\TEMP"));
        Assert.Equal((false, false), await FoundAsync(filter => filter.Search = "~"));
        Assert.Equal((true, true), await FoundAsync(filter => filter.Priorities = ["high", "Low"]));
        Assert.Equal((false, false), await FoundAsync(filter => filter.Priorities = ["Low"]));
        Assert.Equal((false, true), await FoundAsync(filter => filter.Statuses = ["todo"]));
        Assert.Equal((false, true), await FoundAsync(filter => filter.EventTypes = ["Meeting"]));

        var agenda = await _calendar.GetAgendaAsync(new CalendarFilterDto { ProductId = product.Id, StartDate = Start.Date, EndDate = Start.Date }, owner);
        Assert.Equal([("event", id, Start), ("task", task, Start)], agenda.Select(item => (item.Source, item.Id, item.StartDateTime)));
        var overlay = Assert.Single(await _calendar.GetTasksAsync(new CalendarFilterDto { ProductId = product.Id, StartDate = Start.Date, EndDate = Start.Date }, owner));
        Assert.Equal(("todo", "todo"), (overlay.Status, overlay.ColumnLabel));
    }

    [Fact]
    public async Task Event_is_visible_to_those_it_is_shared_with()
    {
        var product = await test.Data.ProductAsync();
        var guest = await test.Data.NewMemberAsync(product.Id);
        var colleague = await test.Data.NewMemberAsync(product.Id);
        var other = await test.Data.NewMemberAsync(product.Id);
        var department = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, 'Sales')", new { product.Id }, "ID");
        await test.Data.ExecuteAsync("INSERT INTO dbo.Department_Users (Department_ID, User_ID) VALUES (@department, @colleague)", new { department, colleague });

        async Task<string> ViewersAsync(string visibility)
        {
            var request = Event(product.Id, guest);
            (request.Visibility, request.DepartmentId) = (visibility, department);
            var id = await _calendar.CreateEventAsync(request, product.OwnerUserId);
            var viewers = "";
            foreach (var (name, user) in new[] { ("owner", product.OwnerUserId), ("guest", guest), ("colleague", colleague), ("other", other) })
            {
                var sees = await _calendar.CanUserViewEventAsync(id, user);
                var notes = true;
                try
                {
                    await _calendar.AddNoteAsync(id, user, name);
                }
                catch (UnauthorizedAccessException)
                {
                    notes = false;
                }
                Assert.Equal(sees, notes);
                viewers += sees ? name + " " : "";
            }
            return viewers.Trim();
        }

        Assert.Equal("owner guest", await ViewersAsync("Private"));
        Assert.Equal("owner guest colleague", await ViewersAsync("Department"));
        Assert.Equal("owner guest colleague other", await ViewersAsync("Company"));
    }

    [Fact]
    public async Task Editing_keeps_answers_and_asks_only_newly_invited_users()
    {
        var product = await test.Data.ProductAsync();
        var guest = await test.Data.NewMemberAsync(product.Id);
        var id = await _calendar.CreateEventAsync(Event(product.Id, guest), product.OwnerUserId);
        async Task<string?> AnswerAsync() => (await _calendar.GetInvitationsAsync(product.Id, guest)).SingleOrDefault(item => item.EventId == id)?.InvitationStatus;

        Assert.Equal("Pending", await AnswerAsync());
        await _calendar.UpdateInvitationStatusAsync(id, guest, new() { Status = "Accepted", ResponseNote = "Yes" });
        await _calendar.UpdateEventAsync(id, Edit(Start.AddHours(1), 30, guest), product.OwnerUserId);
        Assert.Equal("Accepted", await AnswerAsync());
        Assert.InRange((await _calendar.GetEventDetailAsync(id, guest))!.Participants[0].RespondedAt!.Value, TurkeyTime.Now.AddMinutes(-2), TurkeyTime.Now.AddMinutes(2));
        await _calendar.UpdateEventAsync(id, Edit(Start, 30), product.OwnerUserId);
        Assert.Null(await AnswerAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _calendar.UpdateInvitationStatusAsync(id, guest, new() { Status = "Accepted" }));
        await _calendar.UpdateEventAsync(id, Edit(Start, 30, guest), product.OwnerUserId);
        Assert.Equal("Pending", await AnswerAsync());

        var stranger = await test.Data.UserAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _calendar.UpdateEventAsync(id, Edit(Start, 30, stranger), product.OwnerUserId));
        Assert.Equal("Pending", await AnswerAsync());
    }

    [Fact]
    public async Task Reminders_are_planned_in_utc_and_again_only_when_their_time_changes()
    {
        var product = await test.Data.ProductAsync();
        var guest = await test.Data.NewMemberAsync(product.Id);
        var id = await _calendar.CreateEventAsync(Event(product.Id, guest), product.OwnerUserId);
        Task<DateTime> DueAsync(string type) => test.Data.ScalarAsync<DateTime>("""
            SELECT ReminderAtUtc
            FROM dbo.CalendarEventReminderDeliveries
            WHERE CalendarEventId = @id AND UserId = @guest AND DeliveryType = @type
            AND IsDeleted = 0
            """, new { id, guest, type });
        Task<string?> StatusAsync(string type) => test.Data.ScalarAsync<string>("""
            SELECT Status
            FROM dbo.CalendarEventReminderDeliveries
            WHERE CalendarEventId = @id AND UserId = @guest AND DeliveryType = @type
            AND IsDeleted = 0
            """, new { id, guest, type });
        Assert.Equal(Start.AddHours(-3), await DueAsync("Started"));
        Assert.Equal(Start.AddHours(-3).AddMinutes(-30), await DueAsync("Reminder"));

        await test.Data.ExecuteAsync("UPDATE dbo.CalendarEventReminderDeliveries SET Status = 'Sent' WHERE CalendarEventId = @id", new { id });
        await _calendar.UpdateEventAsync(id, Edit(Start, 30, guest), product.OwnerUserId);
        Assert.Equal(("Sent", "Sent"), (await StatusAsync("Reminder"), await StatusAsync("Started")));
        await _calendar.UpdateEventAsync(id, Edit(Start, 60, guest), product.OwnerUserId);
        Assert.Equal(("Pending", "Sent"), (await StatusAsync("Reminder"), await StatusAsync("Started")));
        await _calendar.UpdateEventAsync(id, Edit(Start.AddDays(1), null, guest), product.OwnerUserId);
        Assert.Equal("Pending", await StatusAsync("Started"));

        // Parallel edits wait for each other; none plans a second delivery.
        var edits = Enumerable.Range(1, 6).Select(hour => _calendar.UpdateEventAsync(id, Edit(Start.AddHours(hour), 15, guest), product.OwnerUserId)).ToArray();
        try
        {
            await Task.WhenAll(edits);
        }
        catch (System.Data.Common.DbException) when (!test.IsPostgreSql) { } // SQL Server ends some of them as deadlocks.
        Assert.Equal(4, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.CalendarEventReminderDeliveries WHERE CalendarEventId = @id AND IsDeleted = 0", new { id }));
        var start = (await _calendar.GetEventScheduleAsync(id))!.StartDateTime;
        Assert.Equal(start.AddHours(-3), await DueAsync("Started"));
    }

    [Fact]
    public async Task Event_waits_while_a_note_is_added_and_membership_waits_too()
    {
        var product = await test.Data.ProductAsync();
        var guest = await test.Data.NewMemberAsync(product.Id);
        var id = await _calendar.CreateEventAsync(Event(product.Id, guest), product.OwnerUserId);
        await using var connection = await test.OpenAsync();
        await using var transaction = await TaskRite.Api.Infrastructure.Common.Sql.DbConnectionExtensions.BeginLockingTransactionAsync(connection);
        await CalendarMutationAccess.RequireViewerAsync(connection, transaction, id, guest, default);
        var delete = _calendar.DeleteEventAsync(id, product.OwnerUserId);
        var removal = test.Data.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED = 1 WHERE Product_ID = @Id AND User_ID = @guest", new { product.Id, guest });
        var uninvite = test.Data.ExecuteAsync("UPDATE dbo.CalendarEventParticipants SET IsDeleted = 1 WHERE CalendarEventId = @id", new { id });
        await Task.Delay(500);
        Assert.False(delete.IsCompleted || removal.IsCompleted || uninvite.IsCompleted);
        await transaction.CommitAsync();
        await Task.WhenAll(delete, removal, uninvite);
        Assert.False(await _calendar.EventExistsAsync(id));
    }

    [Fact]
    public async Task Parallel_workers_claim_every_due_reminder_once()
    {
        var product = await test.Data.ProductAsync();
        var due = new List<long>();
        for (var i = 0; i < 12; i++)
            due.AddRange(await DueDeliveriesAsync(product));

        var claims = (await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => new CalendarReminderRepository(test.Configuration).ClaimDueDeliveriesAsync(DateTime.UtcNow, 5))))
            .SelectMany(batch => batch)
            .ToList();
        claims.AddRange(await _reminders.ClaimDueDeliveriesAsync(DateTime.UtcNow, 500));
        var mine = claims.Where(claim => due.Contains(claim.Id)).ToArray();
        Assert.Equal(due.Order(), mine.Select(claim => claim.Id).Order());
        Assert.All(mine, claim => Assert.Equal((1, product.Id, "Ada Lovelace"), (claim.RetryCount, claim.ProductId, claim.RecipientName)));
        Assert.Equal(mine.Length, mine.Select(claim => claim.ClaimId).Distinct().Count());
        Assert.DoesNotContain(await _reminders.ClaimDueDeliveriesAsync(DateTime.UtcNow, 500), claim => due.Contains(claim.Id));
    }

    [Fact]
    public async Task Claimed_reminder_goes_through_its_steps_and_lost_claims_stop()
    {
        var product = await test.Data.ProductAsync();
        var delivery = Assert.Single(await DueDeliveriesAsync(product));
        var claim = await ClaimAsync(delivery);
        Assert.Equal(delivery, (await _reminders.GetAuthorizedRecipientAsync(delivery))!.Id);
        Assert.True(await _reminders.RenewAndAuthorizeAsync(delivery, claim.ClaimId));
        await Assert.ThrowsAsync<CalendarReminderClaimLostException>(() => _reminders.RenewAndAuthorizeAsync(delivery, Guid.NewGuid()));
        await _reminders.MarkNotificationSentAsync(delivery, claim.ClaimId);
        await _reminders.MarkEmailStartedAsync(delivery, claim.ClaimId);
        await _reminders.MarkEmailSentAsync(delivery, claim.ClaimId);
        await _reminders.MarkSentAsync(delivery, claim.ClaimId);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.CalendarEventReminderDeliveries
            WHERE Id = @delivery AND Status = 'Sent' AND SentAtUtc IS NOT NULL
            AND NotificationSentAtUtc IS NOT NULL AND EmailSentAtUtc IS NOT NULL
            """, new { delivery }));
        await Assert.ThrowsAsync<CalendarReminderClaimLostException>(() => _reminders.MarkSentAsync(delivery, claim.ClaimId));
    }

    [Fact]
    public async Task Failed_reminder_is_tried_again_later_unless_its_email_may_have_left()
    {
        var product = await test.Data.ProductAsync();
        var retried = Assert.Single(await DueDeliveriesAsync(product));
        await _reminders.MarkFailedAsync(retried, (await ClaimAsync(retried)).ClaimId, new string('e', 1200), 5);
        Assert.Equal(("Pending", 1000, "NotStarted"), await StateAsync(retried));
        // Two to the power of the first attempt, times five seconds.
        var wait = await test.Data.ScalarAsync<DateTime>(
            "SELECT NextAttemptAtUtc FROM dbo.CalendarReminderClaimsV1 WHERE DeliveryId = @retried",
            new { retried }) - DateTime.UtcNow;
        Assert.InRange(wait.TotalSeconds, 0, 13);
        Assert.DoesNotContain(await _reminders.ClaimDueDeliveriesAsync(DateTime.UtcNow, 500), item => item.Id == retried);
        await test.Data.ExecuteAsync("UPDATE dbo.CalendarReminderClaimsV1 SET NextAttemptAtUtc = NULL WHERE DeliveryId = @retried", new { retried });
        await _reminders.MarkFailedAsync(retried, (await ClaimAsync(retried)).ClaimId, "again", 2);
        Assert.Equal(("Failed", 5, "NotStarted"), await StateAsync(retried));

        var unknown = Assert.Single(await DueDeliveriesAsync(product));
        var claim = await ClaimAsync(unknown);
        await _reminders.MarkEmailStartedAsync(unknown, claim.ClaimId);
        await _reminders.MarkFailedAsync(unknown, claim.ClaimId, "IOException", 5);
        Assert.Equal(("Failed", "email-delivery-unknown".Length, "Unknown"), await StateAsync(unknown));

        // A worker that lost its lease after the e-mail had started, and a delivery that ran out of attempts.
        var abandoned = Assert.Single(await DueDeliveriesAsync(product));
        await _reminders.MarkEmailStartedAsync(abandoned, (await ClaimAsync(abandoned)).ClaimId);
        await test.Data.ExecuteAsync("UPDATE dbo.CalendarReminderClaimsV1 SET LeaseUntilUtc = NULL WHERE DeliveryId = @abandoned", new { abandoned });
        var exhausted = Assert.Single(await DueDeliveriesAsync(product));
        await test.Data.ExecuteAsync("UPDATE dbo.CalendarEventReminderDeliveries SET RetryCount = 5 WHERE Id = @exhausted", new { exhausted });
        await _reminders.ClaimDueDeliveriesAsync(DateTime.UtcNow, 500);
        Assert.Equal(("Failed", "email-delivery-unknown".Length, "Unknown"), await StateAsync(abandoned));
        Assert.Equal(("Failed", "retry-limit".Length, null), await StateAsync(exhausted));
    }

    [Fact]
    public async Task Reminder_stops_when_the_recipient_may_no_longer_see_the_event()
    {
        var product = await test.Data.ProductAsync();
        var delivery = Assert.Single(await DueDeliveriesAsync(product));
        var claim = await ClaimAsync(delivery);
        await test.Data.ExecuteAsync("UPDATE dbo.Products SET Status = 0 WHERE ID = @Id", new { product.Id });
        Assert.Null(await _reminders.GetAuthorizedRecipientAsync(delivery));
        await Assert.ThrowsAsync<CalendarReminderRecipientRevokedException>(() => _reminders.MarkEmailStartedAsync(delivery, claim.ClaimId));
        Assert.False(await _reminders.RenewAndAuthorizeAsync(delivery, claim.ClaimId));
        Assert.Equal(("Failed", "authorization-revoked".Length, "NotStarted"), await StateAsync(delivery));
    }

    /// <summary>Creates an event whose start notice is due now.</summary>
    private async Task<long[]> DueDeliveriesAsync(TestProduct product)
    {
        var request = Event(product.Id);
        request.ReminderMinutes = null;
        var id = await _calendar.CreateEventAsync(request, product.OwnerUserId);
        await test.Data.ExecuteAsync(
            "UPDATE dbo.CalendarEventReminderDeliveries SET ReminderAtUtc = @due WHERE CalendarEventId = @id",
            new { id, due = DateTime.UtcNow.AddMinutes(-1) });
        return [await test.Data.ScalarAsync<long>("SELECT Id FROM dbo.CalendarEventReminderDeliveries WHERE CalendarEventId = @id", new { id })];
    }

    private async Task<CalendarReminderDeliveryDto> ClaimAsync(long delivery)
        => Assert.Single(await _reminders.ClaimDueDeliveriesAsync(DateTime.UtcNow, 500), claim => claim.Id == delivery);

    private async Task<(string Status, int ErrorLength, string? Email)> StateAsync(long delivery) => (
        (await test.Data.ScalarAsync<string>("SELECT Status FROM dbo.CalendarEventReminderDeliveries WHERE Id = @delivery", new { delivery }))!,
        await test.Data.ScalarAsync<int>("SELECT LEN(LastError) FROM dbo.CalendarEventReminderDeliveries WHERE Id = @delivery", new { delivery }),
        await test.Data.ScalarAsync<string>("SELECT EmailDispatchState FROM dbo.CalendarReminderClaimsV1 WHERE DeliveryId = @delivery", new { delivery }));

    private static CreateCalendarEventDto Event(int productId, params int[] invited) => new()
    {
        ProductId = productId,
        Title = "Meeting",
        StartDateTime = Start,
        EndDateTime = Start.AddHours(1),
        Visibility = "Company",
        ReminderMinutes = 30,
        ParticipantUserIds = [.. invited]
    };

    private static UpdateCalendarEventDto Edit(DateTime start, int? reminderMinutes, params int[] invited) => new()
    {
        Title = "Meeting",
        StartDateTime = start,
        EndDateTime = start.AddHours(1),
        Visibility = "Company",
        ReminderMinutes = reminderMinutes,
        ParticipantUserIds = [.. invited]
    };
}
