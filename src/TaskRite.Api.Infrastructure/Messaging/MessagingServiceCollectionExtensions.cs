using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Messaging.Options;

namespace TaskRite.Api.Infrastructure.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddTaskRiteMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>() ?? new MessagingOptions();
        var provider = string.IsNullOrWhiteSpace(options.Provider) ? "Direct" : options.Provider.Trim();

        if (!provider.Equals("Direct", StringComparison.OrdinalIgnoreCase) &&
            !provider.Equals("RabbitMQ", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Messaging:Provider must be either 'Direct' or 'RabbitMQ'.");
        }

        services.Configure<MessagingOptions>(configuration.GetSection(MessagingOptions.SectionName));
        services.AddScoped<NotificationOutboxStore>();
        services.AddScoped<INotificationOutboxQueue>(p => p.GetRequiredService<NotificationOutboxStore>());
        services.AddHealthChecks().AddCheck<NotificationOutboxReadinessCheck>("notification-outbox", tags: new[] { "ready" });
        if (NotificationOutboxStore.DispatcherEnabled(configuration))
            services.AddHostedService<NotificationOutboxWorker>();
        services.AddSingleton<IEmailDeliveryTracker, SqlEmailDeliveryTracker>();
        services.AddSingleton<MessagingQueueNames>();

        if (provider.Equals("RabbitMQ", StringComparison.OrdinalIgnoreCase))
        {
            ValidateRabbitMqOptions(options);
            services.AddSingleton<RabbitMqConnection>();
            services.AddSingleton<IMessagePublisher, RabbitMqMessagePublisher>();
            services.AddScoped<IEmailDispatcher, RabbitMqEmailDispatcher>();
            services.AddScoped<INotificationDispatcher, RabbitMqNotificationDispatcher>();
            services.AddSingleton<ProcessedMessageStore>();
            services.AddHostedService<EmailMessageConsumer>();
            services.AddHostedService<NotificationMessageConsumer>();
            services.AddHealthChecks().AddCheck<RabbitMqHealthCheck>("rabbitmq", tags: new[] { "ready" });
        }
        else
        {
            services.AddScoped<IEmailDispatcher, DirectEmailDispatcher>();
            services.AddScoped<INotificationDispatcher, DirectNotificationDispatcher>();
        }

        services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), tags: new[] { "live" });
        return services;
    }

    private static void ValidateRabbitMqOptions(MessagingOptions options)
    {
        var rabbit = options.RabbitMQ;
        if (string.IsNullOrWhiteSpace(rabbit.HostName))
            throw new InvalidOperationException("Messaging:RabbitMQ:HostName is required when Messaging:Provider is RabbitMQ.");
        if (rabbit.Port <= 0)
            throw new InvalidOperationException("Messaging:RabbitMQ:Port must be greater than zero when Messaging:Provider is RabbitMQ.");
        if (string.IsNullOrWhiteSpace(rabbit.UserName))
            throw new InvalidOperationException("Messaging:RabbitMQ:UserName is required when Messaging:Provider is RabbitMQ.");
        if (string.IsNullOrWhiteSpace(rabbit.Password))
            throw new InvalidOperationException("Messaging:RabbitMQ:Password is required when Messaging:Provider is RabbitMQ.");
        if (string.IsNullOrWhiteSpace(rabbit.VirtualHost))
            throw new InvalidOperationException("Messaging:RabbitMQ:VirtualHost is required when Messaging:Provider is RabbitMQ.");
        if (rabbit.PrefetchCount == 0)
            throw new InvalidOperationException("Messaging:RabbitMQ:PrefetchCount must be greater than zero when Messaging:Provider is RabbitMQ.");
        if (rabbit.MaxRetryCount < 0)
            throw new InvalidOperationException("Messaging:RabbitMQ:MaxRetryCount cannot be negative.");
    }
}



