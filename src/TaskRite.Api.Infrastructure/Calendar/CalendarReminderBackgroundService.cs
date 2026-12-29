using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Calendar;

public sealed class CalendarReminderBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkerReadinessRegistry? _readiness;
    private WorkerReadinessRegistry.Cycle? _progress;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CalendarReminderBackgroundService> _logger;
    private readonly IBackgroundWorkerAlertService _alertService;

    public CalendarReminderBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<CalendarReminderBackgroundService> logger,
        IBackgroundWorkerAlertService alertService,
        WorkerReadinessRegistry? readiness = null)
    {
        _scopeFactory = scopeFactory;
        _readiness = readiness;
        _configuration = configuration;
        _logger = logger;
        _alertService = alertService;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("CalendarReminders:Enabled", true))
        {
            _logger.LogInformation("Calendar reminder worker is disabled.");
            return;
        }

        var intervalSeconds = Math.Max(10, _configuration.GetValue("CalendarReminders:PollingIntervalSeconds", 30));
        var consecutiveFailureCount = 0;

        using var progress = _readiness?.Start(nameof(CalendarReminderBackgroundService), TimeSpan.FromSeconds(intervalSeconds) * 2 + TimeSpan.FromSeconds(30));
        _progress = progress;
        while (!stoppingToken.IsCancellationRequested)
        {
            progress?.Begin();
            try
            {
                await ProcessDueRemindersAsync(stoppingToken);
                consecutiveFailureCount = 0;
                progress?.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _progress?.Failed();
                consecutiveFailureCount++;
                _logger.LogError("FailureType={FailureType} Calendar reminder worker failed. ConsecutiveFailureCount={ConsecutiveFailureCount}", FailureCode.Of(ex), consecutiveFailureCount);
                await _alertService.ReportFailureAsync(new BackgroundWorkerFailureAlert
                {
                    WorkerName = nameof(CalendarReminderBackgroundService),
                    Message = "Calendar reminder worker failed.",
                    ExceptionType = FailureCode.Of(ex),
                    ExceptionMessage = ex.GetType().Name,
                    ConsecutiveFailureCount = consecutiveFailureCount,
                    Context = new Dictionary<string, string>
                    {
                        ["PollingIntervalSeconds"] = intervalSeconds.ToString()
                    }
                }, stoppingToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), _readiness?.Clock ?? TimeProvider.System, stoppingToken);
        }
    }

    private async Task ProcessDueRemindersAsync(CancellationToken cancellationToken)
    {
        var batchSize = Math.Clamp(_configuration.GetValue("CalendarReminders:BatchSize", 50), 1, 500);
        var maxRetryCount = Math.Clamp(_configuration.GetValue("CalendarReminders:MaxRetryCount", 5), 1, 20);
        var sendEmail = _configuration.GetValue("CalendarReminders:SendEmail", true);

        using var scope = _scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICalendarReminderRepository>();
        var notificationDispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
        var emailDispatcher = scope.ServiceProvider.GetRequiredService<IEmailDispatcher>();

        var deliveries = await repository.ClaimDueDeliveriesAsync(DateTime.UtcNow, batchSize, cancellationToken);
        foreach (var delivery in deliveries)
        {
            try
            {
                if (await repository.RenewAndAuthorizeAsync(delivery.Id, delivery.ClaimId, cancellationToken)
                    && await SendNotificationAsync(delivery, repository, notificationDispatcher, cancellationToken)
                    && (!sendEmail || await SendEmailAsync(delivery, repository, emailDispatcher, cancellationToken)))
                    await repository.MarkSentAsync(delivery.Id, delivery.ClaimId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (CalendarReminderClaimLostException) { continue; }
            catch (Exception ex)
            {
                _progress?.Failed();
                _logger.LogWarning("FailureType={FailureType} Calendar reminder delivery failed. DeliveryId={DeliveryId}", FailureCode.Of(ex), delivery.Id);
                try
                {
                    var error = ex is CalendarReminderRecipientRevokedException ? "authorization-revoked" : ex.GetType().Name;
                    await repository.MarkFailedAsync(delivery.Id, delivery.ClaimId, error, maxRetryCount, cancellationToken);
                }
                catch (CalendarReminderClaimLostException) { /* A newer owner or an expired lease fences this completion. */ }
            }
        }
    }

    // Both steps skip what an earlier attempt already sent, and return false when the recipient lost access meanwhile.
    private async Task<bool> SendNotificationAsync(CalendarReminderDeliveryDto delivery, ICalendarReminderRepository repository, INotificationDispatcher dispatcher, CancellationToken cancellationToken)
    {
        if (delivery.NotificationSentAtUtc.HasValue)
            return true;
        if (!await repository.RenewAndAuthorizeAsync(delivery.Id, delivery.ClaimId, cancellationToken))
            return false;
        await dispatcher.DispatchAsync(CalendarReminderMessages.Notification(delivery, InstallationTimeZone.From(_configuration)), cancellationToken);
        await repository.MarkNotificationSentAsync(delivery.Id, delivery.ClaimId, cancellationToken);
        return true;
    }

    private async Task<bool> SendEmailAsync(CalendarReminderDeliveryDto delivery, ICalendarReminderRepository repository, IEmailDispatcher dispatcher, CancellationToken cancellationToken)
    {
        if (delivery.EmailSentAtUtc.HasValue || string.IsNullOrWhiteSpace(delivery.RecipientEmail))
            return true;
        if (!await repository.RenewAndAuthorizeAsync(delivery.Id, delivery.ClaimId, cancellationToken))
            return false;
        await repository.MarkEmailStartedAsync(delivery.Id, delivery.ClaimId, cancellationToken);
        await dispatcher.DispatchAsync(CalendarReminderMessages.Email(delivery, _configuration, InstallationTimeZone.From(_configuration)), cancellationToken);
        await repository.MarkEmailSentAsync(delivery.Id, delivery.ClaimId, cancellationToken);
        return true;
    }
}
