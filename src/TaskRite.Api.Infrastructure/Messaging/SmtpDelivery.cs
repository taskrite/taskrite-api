using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Authentication;
using TaskRite.Api.Application.Messaging;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>Sends one email over SMTP and tells a certain refusal, which is safe to retry, from an unknown outcome.</summary>
internal static class SmtpDelivery
{
    // The deadline has to pass first: it tells a timeout from a refusal when the client gives up.
    private static readonly TimeSpan ClientTimeoutMargin = TimeSpan.FromSeconds(1);

    public static async Task SendAsync(SmtpClient smtp, MailMessage mail, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        // SmtpClient waits for the answer to the message without looking at the token; only its own timeout ends that wait.
        smtp.Timeout = (int)(timeout + ClientTimeoutMargin).TotalMilliseconds;
        try
        {
            await smtp.SendMailAsync(mail, deadline.Token);
        }
        catch (SmtpException error) when (IsTemporaryRefusal(error, mail))
        {
            throw new MessageDeliveryException(DeliveryOutcome.TransientFailure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Nothing tells how far the send came, so the server may have accepted the message.
            throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        }
        catch (SmtpException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        }
    }

    private static bool IsTemporaryRefusal(SmtpException error, MailMessage mail)
    {
        // The server still delivers to the recipients it accepted, so only a refusal of all of them is certain.
        if (error is SmtpFailedRecipientException refused)
        {
            var refusals = refused is SmtpFailedRecipientsException several ? several.InnerExceptions : [refused];
            return refusals.Length == mail.To.Count + mail.CC.Count + mail.Bcc.Count
                && refusals.Any(refusal => IsTemporaryReply(refusal.StatusCode));
        }

        // SmtpClient reports these two only while it connects; a connection lost later is an IOException.
        return IsTemporaryReply(error.StatusCode) || error.InnerException is SocketException or AuthenticationException;
    }

    private static bool IsTemporaryReply(SmtpStatusCode status) => (int)status is >= 400 and < 500;
}
