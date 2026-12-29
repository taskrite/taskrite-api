using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface INotificationDeliveryService
{
    Task SendNotificationAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default);
}
