using TaskRite.Api.Application.Messaging.Contracts;

namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface IEmailDispatcher
{
    Task DispatchAsync(SendEmailMessage message, CancellationToken cancellationToken = default);
}

