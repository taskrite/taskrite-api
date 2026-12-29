using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Infrastructure.Calls;

public interface ITurnClient
{
    Task<TurnCredentials> GenerateAsync(CancellationToken ct);
    Task RevokeAsync(string username, CancellationToken ct);
}

public sealed class CloudflareTurnClient(IHttpClientFactory factory, CallOptions options,
    ILogger<CloudflareTurnClient> logger) : ITurnClient
{
    private HttpRequestMessage Request(string path) => new(HttpMethod.Post,
        "https://rtc.live.cloudflare.com/v1/turn/keys/" + Uri.EscapeDataString(options.KeyId) + path)
    { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", options.ApiToken) } };

    public async Task<TurnCredentials> GenerateAsync(CancellationToken ct)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(options.KeyId) || string.IsNullOrWhiteSpace(options.ApiToken))
            throw new HubException("Voice calls are not configured yet.");
        try
        {
            using var request = Request("/credentials/generate-ice-servers");
            request.Content = JsonContent.Create(new { ttl = options.TtlSeconds });
            using var response = await factory.CreateClient("CallTurn").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException("TURN unavailable");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return new(ReadServers(json.RootElement), DateTimeOffset.UtcNow.AddSeconds(options.TtlSeconds));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            // Never log provider response, URL (contains key id), credentials or exception body.
            logger.LogWarning("TURN credential generation unavailable.");
            throw new HubException("A secure media connection could not be established. Please try again.");
        }
    }

    private static TurnServer[] ReadServers(JsonElement root)
    {
        var servers = new List<TurnServer>();
        var entries = root.GetProperty("iceServers");
        // Cloudflare deployments have returned both an array and a single server object.
        var items = entries.ValueKind == JsonValueKind.Array ? entries.EnumerateArray().ToArray() : new[] { entries };
        foreach (var entry in items)
        {
            var urls = entry.GetProperty("urls");
            var values = urls.ValueKind == JsonValueKind.Array ? urls.EnumerateArray().Select(v => v.GetString() ?? "") : new[] { urls.GetString() ?? "" };
            var relay = values.Where(IsCloudflareRelay).ToArray();
            if (relay.Length == 0)
                continue;
            var username = entry.GetProperty("username").GetString();
            var credential = entry.GetProperty("credential").GetString();
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(credential))
                throw new JsonException();
            servers.Add(new(relay, username, credential));
        }
        if (servers.Count == 0)
            throw new JsonException();
        return servers.ToArray();
    }

    public static bool IsCloudflareRelay(string value)
    {
        // TURN URIs are opaque URIs, not HTTP URLs.
        var match = Regex.Match(value,
            @"^turns?:turn\.cloudflare\.com(?::\d{1,5})?(?:\?transport=(?:udp|tcp))?$",
            RegexOptions.IgnoreCase);
        return match.Success;
    }

    public async Task RevokeAsync(string username, CancellationToken ct)
    {
        try
        {
            using var request = Request("/credentials/" + Uri.EscapeDataString(username) + "/revoke");
            using var response = await factory.CreateClient("CallTurn").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("TURN credential revocation unavailable; TTL remains the fallback.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning("TURN credential revocation unavailable; TTL remains the fallback.");
        }
    }
}
