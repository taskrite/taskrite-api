using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface IEmailDeliveryTracker
{
    Task<Guid?> BeginAsync(string kind, int entityId, CancellationToken cancellationToken = default);
    Task<string> StatusAsync(string kind, int entityId, CancellationToken cancellationToken = default);
    Task QueuedAsync(string kind, int entityId, Guid attempt, CancellationToken cancellationToken = default);
    Task FailedAsync(string kind, int entityId, Guid attempt, CancellationToken cancellationToken = default);
    Task DeliverAsync(SendEmailMessage message, Func<Task> send, CancellationToken cancellationToken = default);
}
