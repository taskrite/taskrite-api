namespace TaskRite.Api.Infrastructure.Common.Observability;

/// <summary>Reduces label values to small fixed sets, so that metrics stay low-cardinality and carry no customer data.</summary>
internal static class MetricLabelValues
{
    private const int MaxTextLength = 80;

    internal static string StatusClass(int statusCode) => statusCode is >= 100 and <= 599 ? (statusCode / 100) + "xx" : "unknown";

    internal static string Method(string method) => method.ToUpperInvariant() switch
    {
        "GET" => "get",
        "POST" => "post",
        "PUT" => "put",
        "PATCH" => "patch",
        "DELETE" => "delete",
        "HEAD" => "head",
        "OPTIONS" => "options",
        _ => "other"
    };

    /// <summary>The API family of a raw path. Only known families are named, because the path is client input.</summary>
    internal static string Route(string route)
    {
        var path = route.Split('?', 2)[0].Trim('/').ToLowerInvariant().Split('/');
        if (path.Length == 0 || path[0].Length == 0)
            return "/";
        if (path[0] == "api" && path.Length > 1 && path[1] is "products" or "tasks" or "auth" or "support-tickets" or "users" or "notifications" or "calendar" or "todos" or "dashboard")
            return "/api/" + path[1];
        return path[0] == "health" ? "/health" : "/other";
    }

    internal static string Outcome(string value) => Text(value) switch
    {
        "ok" or "succeeded" => "success",
        "failed" or "error" => "failure",
        var other => other
    };

    internal static string Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";
        var characters = value.Trim().ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '/' ? character : '_')
            .ToArray();
        var normalized = new string(characters).Trim('_');
        if (normalized.Length == 0)
            return "unknown";
        return normalized.Length > MaxTextLength ? normalized[..MaxTextLength] : normalized;
    }
}
