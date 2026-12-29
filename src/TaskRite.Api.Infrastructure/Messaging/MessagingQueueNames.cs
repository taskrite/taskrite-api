using Microsoft.Extensions.Options;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Options;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class MessagingQueueNames
{
    private readonly string? _prefix;

    public MessagingQueueNames(IOptions<MessagingOptions> options)
    {
        _prefix = string.IsNullOrWhiteSpace(options.Value.InstancePrefix)
            ? null
            : options.Value.InstancePrefix.Trim().Trim('.');
    }

    public string EmailSend => WithPrefix("taskrite.email.send");
    public string NotificationCreate => WithPrefix("taskrite.notification.create");
    public string EmailSendDeadLetter => DeadLetterOf(EmailSend);
    public string NotificationCreateDeadLetter => DeadLetterOf(NotificationCreate);

    public string GetQueueName(string messageType) => messageType switch
    {
        MessagingMessageTypes.EmailSend => EmailSend,
        MessagingMessageTypes.NotificationCreate => NotificationCreate,
        _ => throw new InvalidOperationException($"Unsupported message type '{messageType}'.")
    };

    public static string DeadLetterOf(string queueName) => queueName + ".dlq";

    private string WithPrefix(string queueName) => string.IsNullOrWhiteSpace(_prefix) ? queueName : _prefix + "." + queueName;
}
