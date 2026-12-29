using System.Diagnostics;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Messaging;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>The outcome of a send for each point where an SMTP server can fail. The server is a scripted one on the loopback address.</summary>
public sealed class SmtpDeliveryTests
{
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("MAIL", "451 try later")]
    [InlineData("RCPT", "450 mailbox busy")]
    [InlineData("DATA", "421 closing")]
    [InlineData(".", "452 no storage")]
    public async Task Temporary_refusal_is_safe_to_retry(string command, string reply)
    {
        await using var server = new ScriptedSmtpServer(new() { [command] = reply });

        Assert.Equal(DeliveryOutcome.TransientFailure, await OutcomeAsync(server.Port, LongEnough));
    }

    [Fact]
    public async Task Server_that_cannot_be_reached_is_safe_to_retry()
    {
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();

        Assert.Equal(DeliveryOutcome.TransientFailure, await OutcomeAsync(port, LongEnough));
    }

    [Theory]
    [InlineData("MAIL", "550 refused")]
    [InlineData(".", "554 refused")]
    public async Task Permanent_refusal_is_not_offered_for_retry(string command, string reply)
    {
        await using var server = new ScriptedSmtpServer(new() { [command] = reply });

        await Assert.ThrowsAsync<SmtpException>(() => SendAsync(server.Port, LongEnough));
    }

    [Fact]
    public async Task Connection_lost_after_the_data_is_not_offered_for_retry()
    {
        await using var server = new ScriptedSmtpServer(new() { ["."] = ScriptedSmtpServer.Disconnect });

        await Assert.ThrowsAsync<SmtpException>(() => SendAsync(server.Port, LongEnough));
        Assert.True(server.ReceivedData);
    }

    [Fact]
    public async Task Refusal_of_one_of_two_recipients_is_not_offered_for_retry()
    {
        await using var server = new ScriptedSmtpServer(new() { ["RCPT TO:<second@fixture.invalid>"] = "450 mailbox busy" });

        await Assert.ThrowsAnyAsync<SmtpFailedRecipientException>(() => SendAsync(server.Port, LongEnough, "second@fixture.invalid"));
        Assert.True(server.ReceivedData);
    }

    [Fact]
    public async Task Temporary_refusal_of_every_recipient_is_safe_to_retry()
    {
        await using var server = new ScriptedSmtpServer(new() { ["RCPT"] = "450 mailbox busy" });

        Assert.Equal(DeliveryOutcome.TransientFailure, await OutcomeAsync(server.Port, LongEnough, "second@fixture.invalid"));
        Assert.False(server.ReceivedData);
    }

    [Theory]
    [InlineData("connect")]
    [InlineData(".")]
    public async Task Silent_server_ends_at_the_timeout_with_an_unknown_outcome(string silentAt)
    {
        await using var server = new ScriptedSmtpServer(new() { [silentAt] = ScriptedSmtpServer.Silence });
        var clock = Stopwatch.StartNew();

        Assert.Equal(DeliveryOutcome.Unknown, await OutcomeAsync(server.Port, TimeSpan.FromSeconds(1)));
        Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(900), LongEnough);
    }

    [Fact]
    public async Task Cancelled_send_stays_a_cancellation()
    {
        await using var server = new ScriptedSmtpServer(new() { ["connect"] = ScriptedSmtpServer.Silence });
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(server.Port, LongEnough, null, stopping.Token));
    }

    [Fact]
    public async Task Failed_read_of_the_settings_is_safe_to_retry()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=tcp:127.0.0.1,1;Connect Timeout=1;ConnectRetryCount=0;Pooling=false;Encrypt=false;User Id=fixture;Password=fixture"
        }).Build();
        var service = new EmailService(configuration, NullLogger<EmailService>.Instance);

        var error = await Assert.ThrowsAsync<MessageDeliveryException>(() => service.SendEmailAsync(GraphEmailTransportTests.Mail()));

        Assert.Equal(DeliveryOutcome.TransientFailure, error.Outcome);
    }

    [Fact]
    public async Task Refused_message_passes_the_fence_again_and_is_delivered_by_the_retry()
    {
        var durable = new HashSet<string>();
        await using var refusing = new ScriptedSmtpServer(new() { ["."] = "451 try later" });
        await using var accepting = new ScriptedSmtpServer([]);
        Task Attempt(int number, int port) => EmailDeliveryExecution.FencedAsync(
            () => EmailDeliveryExecution.BeginAttemptAsync(number, key => Task.FromResult(durable.Contains(key)), key => Task.FromResult(durable.Add(key))),
            () => Task.FromResult(durable.Add($"email.send.v1:rejected:{number}")),
            () => SendAsync(port, LongEnough));

        var refusal = await Assert.ThrowsAsync<MessageDeliveryException>(() => Attempt(0, refusing.Port));
        Assert.NotNull(EmailRetryPolicy.Delay(GraphEmailTransportTests.Mail(), refusal, 0, 3, DateTime.UtcNow));
        await Attempt(1, accepting.Port);

        Assert.True(accepting.ReceivedData);
    }

    private static async Task<DeliveryOutcome> OutcomeAsync(int port, TimeSpan timeout, string? secondRecipient = null)
        => (await Assert.ThrowsAsync<MessageDeliveryException>(() => SendAsync(port, timeout, secondRecipient))).Outcome;

    private static async Task SendAsync(int port, TimeSpan timeout, string? secondRecipient = null, CancellationToken cancellationToken = default)
    {
        using var smtp = new SmtpClient("127.0.0.1", port);
        using var mail = new MailMessage("sender@fixture.invalid", "first@fixture.invalid", "Fixture", "Synthetic body");
        if (secondRecipient != null)
            mail.To.Add(secondRecipient);
        await SmtpDelivery.SendAsync(smtp, mail, timeout, cancellationToken);
    }

    /// <summary>Accepts every command except the scripted ones. "connect" stands for the greeting and "." for the end of the message.</summary>
    private sealed class ScriptedSmtpServer : IAsyncDisposable
    {
        public const string Silence = "";
        public const string Disconnect = "disconnect";

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, string> _script;
        private readonly Task _session;

        public ScriptedSmtpServer(Dictionary<string, string> script)
        {
            _script = script;
            _listener.Start();
            _session = ServeAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public bool ReceivedData { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _session;
            _stop.Dispose();
        }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                var line = "connect";
                while (line != null && await AnswerAsync(client.GetStream(), line))
                    line = await ReadCommandAsync(reader, line);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or SocketException) { /* The client or the test ended the session. */ }
        }

        private async Task<string?> ReadCommandAsync(StreamReader reader, string previous)
        {
            var line = await reader.ReadLineAsync(_stop.Token);
            if (previous != "DATA")
                return line;

            while (line is not null and not ".")
                line = await reader.ReadLineAsync(_stop.Token);
            ReceivedData = line == ".";
            return line;
        }

        private async Task<bool> AnswerAsync(NetworkStream stream, string line)
        {
            var reply = _script.FirstOrDefault(step => line.StartsWith(step.Key, StringComparison.OrdinalIgnoreCase)).Value ?? DefaultReply(line);
            if (reply == Disconnect)
                return false;
            if (reply == Silence)
                await Task.Delay(Timeout.Infinite, _stop.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\r\n"), _stop.Token);
            return true;
        }

        private static string DefaultReply(string line) => line switch
        {
            "connect" => "220 fixture",
            "DATA" => "354 go on",
            _ => "250 ok"
        };
    }
}
