using System.Data.Common;
using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>Sends email through the SMTP server that the administrator stored in the database.</summary>
public class EmailService : IEmailDeliveryService
{
    private readonly TaskRiteDatabase _database;
    private readonly string? _fromNameOverride;
    private readonly ILogger<EmailService>? _logger;

    public EmailService(IConfiguration configuration, ILogger<EmailService>? logger = null)
    {
        _logger = logger;
        // Configured system name wins over Smtp_Settings.From_Name (which is often the mailbox, e.g. "noreply").
        _fromNameOverride = SystemEmailSenderName.Configured(configuration);
        _database = TaskRiteDatabase.From(configuration);
    }

    public Task SendEmailAsync(string recipient, string subject, string body, bool isHtml = false, CancellationToken cancellationToken = default)
        => SendEmailAsync(new SendEmailMessage { To = recipient, Subject = subject, Body = body, IsHtml = isHtml }, cancellationToken);

    public async Task SendEmailAsync(SendEmailMessage message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message.To))
            throw new InvalidOperationException("Recipient email is required");

        if (string.IsNullOrWhiteSpace(message.Subject))
            throw new InvalidOperationException("Email subject is required");

        if (string.IsNullOrWhiteSpace(message.Body))
            throw new InvalidOperationException("Email body is required");

        var settings = await TryReadSettingsAsync(cancellationToken)
            ?? throw new InvalidOperationException("SMTP configuration not found");
        using var smtp = new SmtpClient(settings.Host, settings.Port)
        {
            Credentials = new NetworkCredential(settings.UserName, settings.Password),
            EnableSsl = settings.EnableSsl
        };
        using var mail = CreateMail(message, settings);
        await SmtpDelivery.SendAsync(smtp, mail, EmailDeliveryBudget.Remaining(message, DateTime.UtcNow), cancellationToken);
    }

    // Nothing was sent yet, so a failed read is safe to retry.
    private async Task<SmtpSettings?> TryReadSettingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ReadSettingsAsync(cancellationToken);
        }
        catch (DbException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw SettingsUnavailable(error);
        }
        catch (InvalidOperationException error)
        {
            // An exhausted connection pool is reported this way.
            throw SettingsUnavailable(error);
        }
    }

    private MessageDeliveryException SettingsUnavailable(Exception error)
    {
        _logger?.LogWarning("SMTP settings could not be read. FailureType={FailureType}", FailureCode.Of(error));
        return new MessageDeliveryException(DeliveryOutcome.TransientFailure);
    }

    private async Task<SmtpSettings?> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand($@"SELECT{_database.Dialect.Top("1")}Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name
                  FROM dbo.Smtp_Settings
                  WHERE Is_Deleted = 0 AND Is_Active = 1
                  ORDER BY ID DESC{_database.Dialect.Limit("1")}");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new SmtpSettings
        {
            Host = reader.GetString(0),
            Port = reader.GetInt32(1),
            UserName = reader.GetString(2),
            Password = reader.GetString(3),
            EnableSsl = reader.GetBoolean(4),
            FromEmail = reader.GetString(5),
            FromName = _fromNameOverride ?? SystemEmailSenderName.Clean(reader.GetString(6)) ?? SystemEmailSenderName.Default
        };
    }

    private static MailMessage CreateMail(SendEmailMessage message, SmtpSettings settings)
    {
        var mail = new MailMessage
        {
            From = new MailAddress(settings.FromEmail, settings.FromName),
            Subject = message.Subject,
            Body = message.Body,
            IsBodyHtml = message.IsHtml,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
            HeadersEncoding = Encoding.UTF8
        };

        mail.To.Add(message.To);
        foreach (var address in message.Cc)
            mail.CC.Add(address);
        foreach (var address in message.Bcc)
            mail.Bcc.Add(address);
        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
            mail.ReplyToList.Add(new MailAddress(message.ReplyTo));
        return mail;
    }

    // A class and not a record: the generated text of a record would contain the password.
    private sealed class SmtpSettings
    {
        internal required string Host { get; init; }
        internal required int Port { get; init; }
        internal required string UserName { get; init; }
        internal required string Password { get; init; }
        internal required bool EnableSsl { get; init; }
        internal required string FromEmail { get; init; }
        internal required string FromName { get; init; }
    }
}
