namespace TaskRite.Api.Application.Messaging.Dispatching;

public enum SystemEmailProvider { Smtp, MicrosoftGraph }

public interface IEmailProviderPolicy
{
    SystemEmailProvider Provider { get; }
    bool RequiresSmtpSettings { get; }
}
