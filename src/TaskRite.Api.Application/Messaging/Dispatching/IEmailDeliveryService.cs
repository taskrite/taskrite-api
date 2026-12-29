using TaskRite.Api.Application.Messaging.Contracts;
namespace TaskRite.Api.Application.Messaging.Dispatching;

public interface IEmailDeliveryService
{
    Task SendEmailAsync(string recipient, string subject, string body, bool isHtml = false, CancellationToken cancellationToken = default);

    Task SendEmailAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
        => SendEmailAsync(message.To, message.Subject, message.Body, message.IsHtml, cancellationToken);
}
