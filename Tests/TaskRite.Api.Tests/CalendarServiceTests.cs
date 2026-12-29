using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CalendarServiceTests
{
    [Fact]
    public async Task GetEvent_ForeignProductRoute_ReturnsNotFoundWithoutLoadingDetail()
    {
        var repository = new FakeCalendarRepository
        {
            EventProductId = 42,
            CanView = true
        };
        var service = CreateService(repository);

        var result = await service.GetEventAsync(7, productId: 99);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
        Assert.False(repository.DetailRequested);
    }

    [Fact]
    public async Task UpdateEvent_ForeignEvent_ReturnsForbiddenWithoutWriting()
    {
        var repository = new FakeCalendarRepository
        {
            EventProductId = 42,
            CanEdit = false
        };
        var service = CreateService(repository);

        var result = await service.UpdateEventAsync(7, ValidUpdateRequest());

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(repository.UpdateCalled);
    }

    [Fact]
    public async Task DeleteEvent_ForeignEvent_ReturnsForbiddenWithoutWriting()
    {
        var repository = new FakeCalendarRepository
        {
            EventProductId = 42,
            CanEdit = false
        };
        var service = CreateService(repository);

        var result = await service.DeleteEventAsync(7);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(repository.DeleteCalled);
    }

    [Fact]
    public async Task UpdateEvent_ValidatesRelatedTaskAgainstExistingEventProduct()
    {
        var repository = new FakeCalendarRepository
        {
            EventProductId = 42,
            CanEdit = true,
            RelatedTaskExists = false
        };
        var service = CreateService(repository);

        var result = await service.UpdateEventAsync(7, ValidUpdateRequest(relatedTaskId: 99));

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.True(repository.RelatedTaskLookup.HasValue);
        Assert.Equal(42, repository.RelatedTaskLookup.Value.ProductId);
        Assert.Equal(99, repository.RelatedTaskLookup.Value.TaskId);
    }

    [Fact]
    public async Task UpdateEvent_ValidatesDepartmentAgainstExistingEventProduct()
    {
        var repository = new FakeCalendarRepository
        {
            EventProductId = 42,
            CanEdit = true,
            RelatedTaskExists = true,
            DepartmentExists = false
        };
        var service = CreateService(repository);

        var result = await service.UpdateEventAsync(7, ValidUpdateRequest(departmentId: 12, visibility: "Department"));

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.True(repository.DepartmentLookup.HasValue);
        Assert.Equal(42, repository.DepartmentLookup.Value.ProductId);
        Assert.Equal(12, repository.DepartmentLookup.Value.DepartmentId);
    }

    [Theory]
    [InlineData(false, "calendar_date_range_invalid")]
    [InlineData(true, "calendar_reminder_in_past")]
    public async Task UpdateEvent_LocalBusinessFailureCarriesSafeCodeWithoutWriting(bool reminder, string code)
    {
        var repository = new FakeCalendarRepository { EventProductId = 42, CanEdit = true };
        var request = ValidUpdateRequest();
        if (reminder)
        {
            request.StartDateTime = DateTime.Now.AddDays(-2);
            request.EndDateTime = DateTime.Now.AddDays(-1);
            request.ReminderMinutes = 30;
        }
        else
            request.EndDateTime = request.StartDateTime.AddHours(-1);
        var result = await CreateService(repository).UpdateEventAsync(7, request);
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Equal(code, result.Code);
        Assert.False(repository.UpdateCalled);
    }

    [Fact]
    public async Task UpdateEvent_DenialDoesNotDiscloseValidationCode()
    {
        var repository = new FakeCalendarRepository { EventProductId = 42, CanEdit = false };
        var request = ValidUpdateRequest();
        request.EndDateTime = request.StartDateTime.AddHours(-1);
        var result = await CreateService(repository).UpdateEventAsync(7, request);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Null(result.Code);
        Assert.False(repository.UpdateCalled);
    }

    [Theory]
    [InlineData(0, 30, true)]
    [InlineData(0, 60, false)]
    [InlineData(-1, 30, false)]
    [InlineData(0, null, true)]
    public async Task UpdateEvent_AfterItsReminderPassed_ChecksTheReminderOnlyWhenTheScheduleChanged(int movedByHours, int? reminderMinutes, bool allowed)
    {
        var start = new DateTime(2020, 1, 1, 10, 0, 0);
        var repository = new FakeCalendarRepository { Schedule = new(start, 30) };
        var request = ValidUpdateRequest();
        request.StartDateTime = start.AddHours(movedByHours);
        request.EndDateTime = start.AddHours(1);
        request.ReminderMinutes = reminderMinutes;

        var result = await CreateService(repository).UpdateEventAsync(7, request);

        Assert.Equal(allowed, repository.UpdateCalled);
        Assert.Equal(allowed ? null : "calendar_reminder_in_past", result.Code);
    }

    [Fact]
    public async Task CreateEvent_WithReminderInThePast_IsRefused()
    {
        var start = DateTime.Now.AddDays(-2);

        var result = await CreateService(new FakeCalendarRepository()).CreateEventAsync(new()
        {
            ProductId = 42,
            Title = "Planning",
            StartDateTime = start,
            EndDateTime = start.AddHours(1),
            EventType = "Meeting",
            Visibility = "Team",
            ReminderMinutes = 30
        });

        Assert.Equal("calendar_reminder_in_past", result.Code);
    }

    [Fact]
    public async Task CreateEvent_StoresTheMoment_AndKeepsTheDaysOfAnAllDayEvent()
    {
        var repository = new FakeCalendarRepository();
        var service = CreateService(repository, "America/New_York");
        CreateCalendarEventDto Request(DateTime start, bool allDay) => new()
        {
            ProductId = 42,
            Title = "Planning",
            EventType = "Meeting",
            Visibility = "Team",
            StartDateTime = start,
            EndDateTime = start.AddHours(1),
            AllDay = allDay
        };

        // Without an offset: the clock of the installation. New York is seven hours behind Turkey in July.
        Assert.True((await service.CreateEventAsync(Request(new(2030, 7, 1, 10, 0, 0), false))).Succeeded);
        Assert.Equal(new DateTime(2030, 7, 1, 17, 0, 0), repository.Created!.StartDateTime);
        // With an offset: that moment.
        Assert.True((await service.CreateEventAsync(Request(new(2030, 7, 1, 10, 0, 0, DateTimeKind.Utc), false))).Succeeded);
        Assert.Equal(new DateTime(2030, 7, 1, 13, 0, 0), repository.Created!.StartDateTime);
        Assert.True((await service.CreateEventAsync(Request(new(2030, 7, 1), true))).Succeeded);
        Assert.Equal(new DateTime(2030, 7, 1), repository.Created!.StartDateTime);
    }

    [Fact]
    public async Task CreateEvent_LaterTodayInNewYork_MayHaveAReminder()
    {
        var zone = InstallationTimeZone.Find("America/New_York")!;
        var start = zone.Now.AddHours(1);
        var result = await CreateService(new FakeCalendarRepository(), zone.Id).CreateEventAsync(new()
        {
            ProductId = 42,
            Title = "Planning",
            EventType = "Meeting",
            Visibility = "Team",
            StartDateTime = start,
            EndDateTime = start.AddHours(1),
            ReminderMinutes = 30
        });
        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public async Task GetEvents_WithAnUnknownTimeZone_IsRefused()
    {
        var result = await CreateService(new FakeCalendarRepository()).GetEventsAsync(new() { ProductId = 42, TimeZone = "Mars/Base" });
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
    }

    private static CalendarService CreateService(FakeCalendarRepository repository, string timeZone = "Europe/Istanbul")
    {
        return new CalendarService(new FakeCurrentUserService(), new FakeProductAccessService(), repository, InstallationTimeZone.Find(timeZone)!);
    }

    private static UpdateCalendarEventDto ValidUpdateRequest(int? relatedTaskId = null, int? departmentId = null, string visibility = "Team")
    {
        return new UpdateCalendarEventDto
        {
            Title = "Planning",
            StartDateTime = DateTime.Now.AddDays(2),
            EndDateTime = DateTime.Now.AddDays(2).AddHours(1),
            EventType = "Meeting",
            Visibility = visibility,
            RelatedTaskId = relatedTaskId,
            DepartmentId = departmentId
        };
    }

    private sealed class FakeCurrentUserService : ICurrentUserService
    {
        public int UserId => 5;
        public bool IsAuthenticated => true;
    }

    private sealed class FakeProductAccessService : IProductAccessService
    {
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakeCalendarRepository : ICalendarRepository
    {
        public int? EventProductId { get; init; } = 42;
        public CalendarEventSchedule? Schedule { get; init; } = new(new DateTime(2020, 1, 1), null);
        public bool CanView { get; init; } = true;
        public bool CanEdit { get; init; } = true;
        public bool RelatedTaskExists { get; init; } = true;
        public bool DepartmentExists { get; init; } = true;
        public (int ProductId, int TaskId)? RelatedTaskLookup { get; private set; }
        public (int ProductId, int DepartmentId)? DepartmentLookup { get; private set; }
        public bool DetailRequested { get; private set; }
        public bool UpdateCalled { get; private set; }
        public bool DeleteCalled { get; private set; }

        public Task<bool> ProductExistsAsync(int productId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> EventExistsAsync(int eventId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<int?> GetEventProductIdAsync(int eventId, CancellationToken cancellationToken = default) => Task.FromResult(EventProductId);
        public Task<CalendarEventSchedule?> GetEventScheduleAsync(int eventId, CancellationToken cancellationToken = default) => Task.FromResult(Schedule);
        public Task<bool> CanUserViewEventAsync(int eventId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(CanView);
        public Task<bool> CanUserEditEventAsync(int eventId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(CanEdit);
        public Task<bool> CanUserRespondInvitationAsync(int eventId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> RelatedTaskExistsAsync(int productId, int taskId, CancellationToken cancellationToken = default)
        {
            RelatedTaskLookup = (productId, taskId);
            return Task.FromResult(RelatedTaskExists);
        }

        public Task<bool> DepartmentExistsAsync(int productId, int departmentId, CancellationToken cancellationToken = default)
        {
            DepartmentLookup = (productId, departmentId);
            return Task.FromResult(DepartmentExists);
        }

        public Task<IReadOnlyCollection<CalendarEventDto>> GetEventsAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<CalendarEventDto>>(Array.Empty<CalendarEventDto>());

        public Task<CalendarEventDetailDto?> GetEventDetailAsync(int eventId, int userId, CancellationToken cancellationToken = default)
        {
            DetailRequested = true;
            return Task.FromResult<CalendarEventDetailDto?>(new CalendarEventDetailDto { Id = eventId, ProductId = EventProductId ?? 0, Title = "Foreign event" });
        }

        public CreateCalendarEventDto? Created { get; private set; }

        public Task<int> CreateEventAsync(CreateCalendarEventDto request, int userId, CancellationToken cancellationToken = default)
        {
            Created = request;
            return Task.FromResult(1);
        }

        public Task UpdateEventAsync(int eventId, UpdateCalendarEventDto request, int userId, CancellationToken cancellationToken = default)
        {
            UpdateCalled = true;
            return Task.CompletedTask;
        }

        public Task DeleteEventAsync(int eventId, int userId, CancellationToken cancellationToken = default)
        {
            DeleteCalled = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyCollection<CalendarInvitationDto>> GetInvitationsAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<CalendarInvitationDto>>(Array.Empty<CalendarInvitationDto>());

        public Task UpdateInvitationStatusAsync(int eventId, int userId, UpdateInvitationStatusDto request, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyCollection<CalendarAgendaItemDto>> GetAgendaAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<CalendarAgendaItemDto>>(Array.Empty<CalendarAgendaItemDto>());

        public Task<IReadOnlyCollection<CalendarTaskItemDto>> GetTasksAsync(CalendarFilterDto filter, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyCollection<CalendarTaskItemDto>>(Array.Empty<CalendarTaskItemDto>());

        public Task<int> AddNoteAsync(int eventId, int userId, string note, CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task UpdateNoteAsync(int eventId, int noteId, int userId, string note, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
