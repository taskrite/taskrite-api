using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Options;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class RabbitMqConnection : IDisposable
{
    private readonly MessagingOptions _options;
    private readonly ILogger<RabbitMqConnection> _logger;
    private readonly object _sync = new();
    private readonly Func<RabbitMqOptions, IConnection> _connect;
    private IConnection? _connection;

    public RabbitMqConnection(IOptions<MessagingOptions> options, ILogger<RabbitMqConnection> logger)
        : this(options, logger, Connect) { }

    internal RabbitMqConnection(IOptions<MessagingOptions> options, ILogger<RabbitMqConnection> logger, Func<RabbitMqOptions, IConnection> connect)
    {
        _options = options.Value;
        _logger = logger;
        _connect = connect;
    }

    public bool IsOpen => _connection is { IsOpen: true };

    /// <summary>The open connection; a lost one is replaced. Throws when the broker cannot be reached.</summary>
    public IConnection GetConnection()
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        lock (_sync)
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            CloseQuietly(_connection);
            _connection = _connect(_options.RabbitMQ);
            _connection.ConnectionShutdown += (_, args) =>
                _logger.LogWarning("RabbitMQ connection shutdown. ReplyCode={ReplyCode} Provider={Provider} CustomerInstance={CustomerInstance}", args.ReplyCode, "RabbitMQ", _options.InstancePrefix);
            _connection.CallbackException += (_, args) =>
                _logger.LogError("RabbitMQ callback exception. FailureType={FailureType} Provider={Provider} CustomerInstance={CustomerInstance}", FailureCode.Of(args.Exception), "RabbitMQ", _options.InstancePrefix);
            _connection.ConnectionBlocked += (_, args) =>
                _logger.LogWarning("RabbitMQ connection blocked. Provider={Provider} CustomerInstance={CustomerInstance}", "RabbitMQ", _options.InstancePrefix);
            _connection.ConnectionUnblocked += (_, _) =>
                _logger.LogInformation("RabbitMQ connection unblocked. Provider={Provider} CustomerInstance={CustomerInstance}", "RabbitMQ", _options.InstancePrefix);

            _logger.LogInformation("RabbitMQ connection established. Provider={Provider} CustomerInstance={CustomerInstance}", "RabbitMQ", _options.InstancePrefix);
            return _connection;
        }
    }

    public void Dispose() => CloseQuietly(_connection);

    private static IConnection Connect(RabbitMqOptions rabbit)
    {
        var factory = new ConnectionFactory
        {
            HostName = rabbit.HostName,
            Port = rabbit.Port,
            VirtualHost = rabbit.VirtualHost,
            UserName = rabbit.UserName,
            Password = rabbit.Password,
            RequestedHeartbeat = TimeSpan.FromSeconds(rabbit.RequestedHeartbeatSeconds),
            // Consumers and publishers ask for a new connection themselves. A recovered old one would consume twice.
            AutomaticRecoveryEnabled = false,
            DispatchConsumersAsync = true,
            ClientProvidedName = rabbit.ConnectionName
        };

        if (rabbit.UseSsl)
        {
            factory.Ssl.Enabled = true;
            factory.Ssl.ServerName = rabbit.HostName;
        }

        return factory.CreateConnection();
    }

    private static void CloseQuietly(IConnection? connection)
    {
        try
        {
            connection?.Close();
            connection?.Dispose();
        }
        catch
        {
            // Best-effort graceful shutdown.
        }
    }
}


