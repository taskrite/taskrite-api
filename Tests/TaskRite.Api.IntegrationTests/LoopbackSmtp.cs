using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskRite.Api.IntegrationTests;

// Owned synthetic SMTP sink; never listens outside the signed loopback namespace.
internal sealed class LoopbackSmtp : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<string> messages = new();
    private readonly List<Task> clients = [];
    private readonly Task accept;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public LoopbackSmtp()
    {
        listener.Start();
        accept = Accept();
    }

    private async Task Accept()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var c = await listener.AcceptTcpClientAsync(stop.Token);
                lock (clients)
                    clients.Add(Serve(c));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        using (var r = new StreamReader(client.GetStream(), Encoding.ASCII))
        using (var w = new StreamWriter(client.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" })
        {
            await w.WriteLineAsync("220 synthetic.local ESMTP");
            while (await r.ReadLineAsync(stop.Token) is { } line)
            {
                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
                {
                    await w.WriteLineAsync("250-synthetic.local");
                    await w.WriteLineAsync("250 SIZE 1000000");
                }
                else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await w.WriteLineAsync("354 synthetic input");
                    var text = new StringBuilder();
                    while (await r.ReadLineAsync(stop.Token) is { } body && body != ".")
                        text.AppendLine(body);
                    messages.Enqueue(text.ToString());
                    await w.WriteLineAsync("250 synthetic accepted");
                }
                else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await w.WriteLineAsync("221 bye");
                    return;
                }
                else
                    await w.WriteLineAsync("250 OK");
            }
        }
    }

    public async Task<string> Code()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!timeout.IsCancellationRequested)
        {
            if (messages.TryDequeue(out var raw))
            {
                var parts = Regex.Split(raw, @"\r?\n\r?\n", RegexOptions.None, TimeSpan.FromSeconds(1));
                var body = string.Join("\n\n", parts.Skip(1));
                if (parts[0].Contains("base64", StringComparison.OrdinalIgnoreCase))
                    body = Encoding.UTF8.GetString(Convert.FromBase64String(body));
                else
                    body = Regex.Replace(
                        body.Replace("=\r\n", "").Replace("=\n", ""),
                        "=([0-9A-Fa-f]{2})",
                        m => ((char)Convert.ToByte(m.Groups[1].Value, 16)).ToString());
                var code = Regex.Match(body, @">\s*([0-9]{6})\s*</span>");
                if (code.Success)
                    return code.Groups[1].Value;
                throw new InvalidOperationException("Synthetic SMTP message has no challenge; body is never logged.");
            }
            await Task.Delay(20, timeout.Token);
        }
        throw new TimeoutException("Synthetic SMTP challenge not received.");
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        listener.Stop();
        await accept;
        Task[] active;
        lock (clients)
            active = clients.ToArray();
        try
        {
            await Task.WhenAll(active).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        stop.Dispose();
    }
}
