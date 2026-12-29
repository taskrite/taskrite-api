using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskDueDateReminderBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkerReadinessRegistry? _readiness;
    private readonly IWorkerLeadership? _leadership;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TaskDueDateReminderBackgroundService> _logger;
    private readonly IBackgroundWorkerAlertService _alertService;
    private readonly TaskRiteDatabase _database;
    private readonly InstallationTimeZone _timeZone;

    public TaskDueDateReminderBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<TaskDueDateReminderBackgroundService> logger,
        IBackgroundWorkerAlertService alertService,
        WorkerReadinessRegistry? readiness = null,
        IWorkerLeadership? leadership = null)
    {
        _scopeFactory = scopeFactory;
        _readiness = readiness;
        _leadership = leadership;
        _configuration = configuration;
        _logger = logger;
        _alertService = alertService;
        _database = TaskRiteDatabase.From(configuration);
        _timeZone = InstallationTimeZone.From(configuration);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("TaskDueDateReminders:Enabled", true))
        {
            _logger.LogInformation("Task due date reminder worker is disabled.");
            return;
        }

        var intervalMinutes = Math.Max(5, _configuration.GetValue("TaskDueDateReminders:PollingIntervalMinutes", 30));
        var consecutiveFailureCount = 0;

        using var progress = _readiness?.Start(nameof(TaskDueDateReminderBackgroundService), TimeSpan.FromMinutes(intervalMinutes) * 2 + TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            progress?.Begin();
            try
            {
                if (await _leadership.IsLeaderOrSoleAsync(nameof(TaskDueDateReminderBackgroundService), stoppingToken))
                    await ProcessDueDateRemindersAsync(stoppingToken);
                consecutiveFailureCount = 0;
                progress?.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                progress?.Failed();
                consecutiveFailureCount++;
                _logger.LogError("FailureType={FailureType} Task due date reminder worker failed. ConsecutiveFailureCount={ConsecutiveFailureCount}", FailureCode.Of(ex), consecutiveFailureCount);
                await _alertService.ReportFailureAsync(new BackgroundWorkerFailureAlert
                {
                    WorkerName = nameof(TaskDueDateReminderBackgroundService),
                    Message = "Task due date reminder worker failed.",
                    ExceptionType = FailureCode.Of(ex),
                    ExceptionMessage = ex.GetType().Name,
                    ConsecutiveFailureCount = consecutiveFailureCount,
                    Context = new Dictionary<string, string>
                    {
                        ["PollingIntervalMinutes"] = intervalMinutes.ToString()
                    }
                }, stoppingToken);
            }

            await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), _readiness?.Clock ?? TimeProvider.System, stoppingToken);
        }
    }

    private async Task ProcessDueDateRemindersAsync(CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await TaskDueDateReminderStore.EnsureLogAsync(connection, cancellationToken);

        var reminders = await TaskDueDateReminderStore.FindDueAsync(connection, _timeZone, cancellationToken);
        if (reminders.Count == 0)
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();

        var sent = 0;
        foreach (var reminder in reminders)
        {
            // Claim before sending: the unique log row is the send token, so concurrent instances
            // (or an overlapping tick) cannot both dispatch the same reminder.
            if (!await TaskDueDateReminderStore.TryClaimAsync(connection, reminder, cancellationToken))
                continue;
            var userIds = await TaskDueDateReminderStore.GetRecipientUserIdsAsync(connection, reminder.TaskId, reminder.ProductId, cancellationToken);
            if (userIds.Count == 0)
                continue;

            var message = CreateMessage(reminder, userIds);
            try
            {
                await dispatcher.DispatchAsync(message, cancellationToken);
                sent++;
            }
            catch
            {
                // Give the reminder back so the next tick retries it.
                await TaskDueDateReminderStore.ReleaseClaimAsync(connection, reminder, CancellationToken.None);
                throw;
            }
        }

        _logger.LogInformation("Processed {ReminderCount} task due date reminders.", sent);
    }

    private static CreateNotificationMessage CreateMessage(TaskDueDateReminderStore.Reminder reminder, IReadOnlyCollection<int> userIds)
    {
        var isDueToday = reminder.ReminderType.Equals("due_today", StringComparison.OrdinalIgnoreCase);
        var dueText = reminder.DueDate?.ToString("yyyy-MM-dd") ?? "no due date";
        return new CreateNotificationMessage
        {
            UserIds = userIds,
            ProductId = reminder.ProductId,
            Title = isDueToday ? "Task due today" : "Task due tomorrow",
            Content = $"{reminder.Title} in {reminder.ProductName} is due on {dueText}.",
            Category = "task",
            Icon = "calendar-clock",
            ActionUrl = $"/tasks?productId={reminder.ProductId}&taskId={reminder.TaskId}"
        };
    }
}
