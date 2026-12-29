using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface INotificationDispatcher
{
    Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default);
}

