using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MessagingRegistrationTests
{
    [Fact]
    public void MissingEmailProviderPreservesSmtpRegistration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(BuildConfiguration(new Dictionary<string, string?>()));
        services.AddTaskRiteInfrastructureLayer(BuildConfiguration(new Dictionary<string, string?>()));
        var descriptor = Assert.Single(services.Where(x => x.ServiceType == typeof(IEmailDeliveryService)));
        Assert.Equal(typeof(EmailService), descriptor.ImplementationType);
    }

    [Fact]
    public void MicrosoftGraphProviderRegistersGraphSenderWithoutChangingEmailContract()
    {
        var services = new ServiceCollection();
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["EMAIL_PROVIDER"] = "MicrosoftGraph",
            ["MSGRAPH_TENANT_ID"] = "tenant-guid",
            ["MSGRAPH_CLIENT_ID"] = "client-guid",
            ["MSGRAPH_CLIENT_SECRET"] = "placeholder-secret",
            ["MSGRAPH_SENDER_EMAIL"] = "noreply@example.com"
        });
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTaskRiteInfrastructureLayer(configuration);

        Assert.Contains(services, x => x.ServiceType == typeof(GraphEmailDeliveryService));
        Assert.Contains(services, x => x.ServiceType == typeof(IEmailDeliveryService) && x.ImplementationFactory is not null);
    }

    [Fact]
    public void InvalidEmailProviderIsRejected()
    {
        var services = new ServiceCollection();
        var configuration = BuildConfiguration(new Dictionary<string, string?> { ["EMAIL_PROVIDER"] = "SendGrid" });
        services.AddSingleton<IConfiguration>(configuration);
        var error = Assert.Throws<InvalidOperationException>(() => services.AddTaskRiteInfrastructureLayer(configuration));
        Assert.Contains("EMAIL_PROVIDER", error.Message);
    }

    [Fact]
    public void DirectProviderRegistersDirectDispatchers()
    {
        var services = new ServiceCollection();
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["Messaging:Provider"] = "Direct"
        });

        services.AddTaskRiteMessaging(configuration);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IEmailDispatcher) && descriptor.ImplementationType == typeof(DirectEmailDispatcher));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(INotificationDispatcher) && descriptor.ImplementationType == typeof(DirectNotificationDispatcher));
    }

    [Fact]
    public void ApplicationServicesRegisterNotificationDeliveryServiceMapping()
    {
        var registrationFile = Path.Combine(LocateRepositoryRoot(), "src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs");

        var source = File.ReadAllText(registrationFile);

        Assert.Contains("AddScoped<INotificationDeliveryService, NotificationDeliveryService>", source);
        Assert.Contains("AddScoped<IUserDisplayInfoProvider, UserDisplayInfoProvider>", source);
    }

    [Fact]
    public void RabbitMqProviderRegistersRabbitMqDispatchers()
    {
        var services = new ServiceCollection();
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["Messaging:Provider"] = "RabbitMQ",
            ["Messaging:RabbitMQ:HostName"] = "rabbitmq",
            ["Messaging:RabbitMQ:Port"] = "5672",
            ["Messaging:RabbitMQ:VirtualHost"] = "/",
            ["Messaging:RabbitMQ:UserName"] = "taskrite",
            ["Messaging:RabbitMQ:Password"] = "secret",
            ["Messaging:RabbitMQ:PrefetchCount"] = "10"
        });

        services.AddTaskRiteMessaging(configuration);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IEmailDispatcher) && descriptor.ImplementationType == typeof(RabbitMqEmailDispatcher));
        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(INotificationDispatcher) && descriptor.ImplementationType == typeof(RabbitMqNotificationDispatcher));
    }

    [Fact]
    public void InvalidProviderThrowsClearValidationError()
    {
        var services = new ServiceCollection();
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["Messaging:Provider"] = "Redis"
        });

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddTaskRiteMessaging(configuration));
        Assert.Contains("Messaging:Provider", exception.Message);
    }

    [Fact]
    public async Task DirectEmailDispatcherCallsExistingEmailService()
    {
        var emailService = new FakeEmailService();
        var dispatcher = new DirectEmailDispatcher(emailService, NullLogger<DirectEmailDispatcher>.Instance);
        var message = new SendEmailMessage
        {
            To = "user@example.test",
            Subject = "Subject",
            Body = "Body",
            IsHtml = true
        };

        await dispatcher.DispatchAsync(message);

        Assert.Equal("user@example.test", emailService.LastRecipient);
        Assert.Equal("Subject", emailService.LastSubject);
        Assert.Equal("Body", emailService.LastBody);
        Assert.True(emailService.LastIsHtml);
    }

    [Fact]
    public void ContractsSerializeAndDeserialize()
    {
        var email = new SendEmailMessage
        {
            To = "user@example.test",
            Subject = "Hello",
            Body = "Body",
            IsHtml = false
        };
        var notification = new CreateNotificationMessage
        {
            UserIds = new[] { 12 },
            Title = "Title",
            Content = "Content",
            Category = "mention",
            ActionUrl = "/crm/chat"
        };

        var emailRoundTrip = JsonSerializer.Deserialize<SendEmailMessage>(JsonSerializer.Serialize(email, MessagingJson.Options), MessagingJson.Options);
        var notificationRoundTrip = JsonSerializer.Deserialize<CreateNotificationMessage>(JsonSerializer.Serialize(notification, MessagingJson.Options), MessagingJson.Options);

        Assert.Equal(email.MessageId, emailRoundTrip?.MessageId);
        Assert.Equal(notification.MessageId, notificationRoundTrip?.MessageId);
        Assert.Equal(12, notificationRoundTrip?.UserIds.Single());
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }

    private sealed class FakeEmailService : IEmailDeliveryService
    {
        public string? LastRecipient { get; private set; }
        public string? LastSubject { get; private set; }
        public string? LastBody { get; private set; }
        public bool LastIsHtml { get; private set; }

        public Task SendEmailAsync(string recipient, string subject, string body, bool isHtml = false, CancellationToken cancellationToken = default)
        {
            LastRecipient = recipient;
            LastSubject = subject;
            LastBody = body;
            LastIsHtml = isHtml;
            return Task.CompletedTask;
        }
    }
}
