namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface IMessagePublisher
{
    Task PublishAsync<T>(string messageType, T message, CancellationToken cancellationToken = default);
}

