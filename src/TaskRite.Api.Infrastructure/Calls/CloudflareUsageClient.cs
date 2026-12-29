using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TaskRite.Api.Infrastructure.Calls;

public interface ICloudflareUsageClient { Task<CallUsageMeasurement> ReadAsync(CallUsagePeriod period, CancellationToken ct); }

public sealed class CloudflareUsageClient(IHttpClientFactory factory, CallQuotaOptions options, TimeProvider clock) : ICloudflareUsageClient
{
    private const int MaxResponseBytes = 1_048_576;
    private const int SecondsPerDay = 86400;
    private const int MaxDaysPerQuery = 31;
    private const int QueryBudgetSeconds = 45;

    private async Task<JsonDocument> QueryAsync(string query, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.cloudflare.com/client/v4/graphql");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AnalyticsToken);
        request.Content = JsonContent.Create(new { query });
        using var response = await factory.CreateClient("CallAnalytics").SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("analytics_http_error");
        // Bound provider payload; never return/log raw errors or request bodies.
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new InvalidOperationException("analytics_response_too_large");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        var json = JsonDocument.Parse(buffer.ToArray());
        if (json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind != JsonValueKind.Null &&
            (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0))
        {
            json.Dispose();
            throw new InvalidOperationException("analytics_graphql_error");
        }
        return json;
    }

    private static JsonElement Account(JsonDocument json)
    {
        var accounts = json.RootElement.GetProperty("data").GetProperty("viewer").GetProperty("accounts");
        if (accounts.ValueKind != JsonValueKind.Array || accounts.GetArrayLength() != 1)
            throw new InvalidOperationException("analytics_account_missing");
        return accounts[0];
    }

    public async Task<CallUsageMeasurement> ReadAsync(CallUsagePeriod period, CancellationToken ct)
    {
        if (!options.AnalyticsConfigured)
            throw new InvalidOperationException("analytics_configuration_missing");
        var queried = clock.GetUtcNow();
        if (period.Start > queried || period.End <= queried || period.Start.TimeOfDay != TimeSpan.Zero)
            throw new InvalidOperationException("analytics_period_invalid");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(QueryBudgetSeconds));
        var prefix = "{viewer{accounts(filter:{accountTag:\"" + options.AccountId + "\"}){";
        var daysPerQuery = await ReadDaysPerQueryAsync(prefix, period, queried, budget.Token);
        decimal egress = 0, ingress = 0;
        // Date filters are inclusive. Disjoint UTC date chunks avoid double counting; no dimensions/key filter
        // means a single aggregate covers ALL TURN keys, so a top-N limit cannot omit consumers.
        for (var from = period.Start; from.Date <= queried.UtcDateTime.Date;)
        {
            var to = from.AddDays(daysPerQuery - 1);
            if (to.Date > queried.UtcDateTime.Date)
                to = new DateTimeOffset(queried.UtcDateTime.Date, TimeSpan.Zero);
            var filter = "date_geq:\"" + Date(from) + "\",date_leq:\"" + Date(to) + "\"";
            using var data = await QueryAsync(prefix + "usage:callsTurnUsageAdaptiveGroups(limit:1,filter:{" + filter + "}){sum{egressBytes ingressBytes}}}}}", budget.Token);
            var rows = Account(data).GetProperty("usage");
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 1)
                throw new InvalidOperationException("analytics_aggregate_invalid");
            if (rows.GetArrayLength() == 1)
            {
                var sum = rows[0].GetProperty("sum");
                var sent = sum.GetProperty("egressBytes").GetDecimal();
                var received = sum.GetProperty("ingressBytes").GetDecimal();
                if (sent < 0 || received < 0)
                    throw new InvalidOperationException("analytics_negative_usage");
                egress = checked(egress + sent);
                ingress = checked(ingress + received);
            }
            from = to.AddDays(1);
        }
        return new(period, egress, ingress, queried);
    }

    /// <summary>Checks that the account's dataset covers the whole period and returns how many days one query may span.</summary>
    private async Task<int> ReadDaysPerQueryAsync(string prefix, CallUsagePeriod period, DateTimeOffset queried, CancellationToken ct)
    {
        using var json = await QueryAsync(prefix + "settings{callsTurnUsageAdaptiveGroups{enabled availableFields maxDuration maxPageSize notOlderThan}}}}}", ct);
        var settings = Account(json).GetProperty("settings").GetProperty("callsTurnUsageAdaptiveGroups");
        if (!settings.GetProperty("enabled").GetBoolean() || settings.GetProperty("maxPageSize").GetInt32() < 1
            || !HasField(settings, "sum_egressBytes") || !HasField(settings, "sum_ingressBytes"))
            throw new InvalidOperationException("analytics_schema_unavailable");
        var retention = settings.GetProperty("notOlderThan").GetInt64();
        if ((queried - period.Start).TotalSeconds + QueryBudgetSeconds > retention)
            throw new InvalidOperationException("analytics_retention_incomplete");
        var maxDuration = settings.GetProperty("maxDuration").GetInt64();
        if (maxDuration < SecondsPerDay)
            throw new InvalidOperationException("analytics_duration_unsupported");
        return (int)Math.Clamp(maxDuration / SecondsPerDay - 1, 1, MaxDaysPerQuery);
    }

    private static string Date(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool HasField(JsonElement settings, string name)
        => settings.GetProperty("availableFields").EnumerateArray().Any(field => field.GetString() == name);
}
