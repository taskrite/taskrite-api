using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.DatabaseTests;

/// <summary>The task services with one configuration, and the realtime events they sent.</summary>
internal sealed class TaskServices(IConfiguration configuration)
{
    public EventLog Events { get; } = new();

    public TaskCommandService Commands => new(configuration, Events, NullLogger<TaskCommandService>.Instance);
    public TaskFieldMutationService Fields => new(configuration, Events, NullLogger<TaskFieldMutationService>.Instance);
    public TaskSprintAssignmentService SprintAssignments => new(configuration, Events, NullLogger<TaskSprintAssignmentService>.Instance);
    public TaskSprintCommandService Sprints => new(configuration, NullLogger<TaskSprintCommandService>.Instance, Events);
    public TaskSprintQueryService SprintQueries => new(configuration, NullLogger<TaskSprintQueryService>.Instance);
    public TaskSprintAnalyticsService Analytics => new(configuration, NullLogger<TaskSprintAnalyticsService>.Instance);
    public TaskDetailQueryService Details => new(configuration, NullLogger<TaskDetailQueryService>.Instance);
    public TaskListQueryService Lists => new(configuration, NullLogger<TaskListQueryService>.Instance);
    public TaskHistoryService History => new(configuration, NullLogger<TaskHistoryService>.Instance);
    public TaskMetadataService Metadata => new(configuration, NullLogger<TaskMetadataService>.Instance);
    public TaskPlanningService Planning => new(configuration, Details, NullLogger<TaskPlanningService>.Instance);
    public TaskOrderingService Ordering => new(configuration, NullLogger<TaskOrderingService>.Instance, Events);
    public TaskLinkService Links => new(configuration, NullLogger<TaskLinkService>.Instance);
    public TaskWatcherService Watchers => new(configuration, NullLogger<TaskWatcherService>.Instance);
    public TaskSavedViewService SavedViews => new(configuration, NullLogger<TaskSavedViewService>.Instance);
    public TaskAttachmentService Attachments => new(configuration, NullLogger<TaskAttachmentService>.Instance);
    public TaskCommentService Comments => new(configuration, Events, NullLogger<TaskCommentService>.Instance);
    public TaskNoteService Notes => new(configuration, NullLogger<TaskNoteService>.Instance);
    public TaskSubTaskService SubTasks => new(configuration, Events, NullLogger<TaskSubTaskService>.Instance);
    public TaskEffectivePermissionsService Permissions => new(configuration);

    public async Task<int> CreateTaskAsync(TestProduct product, string title, Action<CreateTaskRequest>? change = null)
    {
        var request = new CreateTaskRequest { ProductId = product.Id, Title = title, ProductColumnId = product.TodoColumnId, Priority = "medium" };
        change?.Invoke(request);
        return Ok(await Commands.CreateTaskAsync(request, product.OwnerUserId)).id;
    }

    public async Task<int> CreateSprintAsync(TestProduct product, string name = "Sprint", int startsInDays = 0)
    {
        var start = TurkeyTime.Now.Date.AddDays(startsInDays);
        return Ok(await Sprints.CreateSprintAsync(new() { ProductId = product.Id, Name = name, StartDate = start, EndDate = start.AddDays(13) }, product.OwnerUserId)).Id;
    }

    public static T Ok<T>(OperationResult<T> result)
    {
        Assert.True(result.Succeeded, $"{result.ErrorType}: {result.Message}");
        return result.Value!;
    }

    public static void Ok(OperationResult result) => Assert.True(result.Succeeded, $"{result.ErrorType}: {result.Message}");

    internal sealed class EventLog : IRealtimeNotifier, IHubClients, IClientProxy
    {
        public ConcurrentQueue<string> Names { get; } = new();
        public IHubClients Clients => this;
        public IClientProxy All => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Names.Enqueue(method);
            return Task.CompletedTask;
        }
    }
}
