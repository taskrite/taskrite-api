namespace TaskRite.Api.Application.Messaging.Options;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";
    public string Provider { get; set; } = "Direct";
    public string? InstancePrefix { get; set; }
    public RabbitMqOptions RabbitMQ { get; set; } = new();
}

public sealed class RabbitMqOptions
{
    public string HostName { get; set; } = "rabbitmq";
    public int Port { get; set; } = 5672;
    public string VirtualHost { get; set; } = "/";
    public string UserName { get; set; } = "taskrite";
    public string? Password { get; set; }
    public bool UseSsl { get; set; }
    public string ConnectionName { get; set; } = "taskrite-api";
    public int RequestedHeartbeatSeconds { get; set; } = 30;
    public int NetworkRecoveryIntervalSeconds { get; set; } = 10;
    public int PublisherConfirmTimeoutSeconds { get; set; } = 10;
    public ushort PrefetchCount { get; set; } = 10;
    public int MaxRetryCount { get; set; } = 3;
}

