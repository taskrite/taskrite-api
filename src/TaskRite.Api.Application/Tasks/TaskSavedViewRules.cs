using System.Text.RegularExpressions;

namespace TaskRite.Api.Application.Tasks;

/// <summary>
/// What a saved board or backlog view may hold: a name plus the filter part of the page URL. The query is rebuilt from
/// a per-page whitelist, so nothing else (task ids, tokens, arbitrary text) is stored or shared.
/// </summary>
public static partial class TaskSavedViewRules
{
    public const int MaxNameLength = 80;
    public const int MaxQueryLength = 1000;
    private const int MaxValueLength = 200;

    // The keys each page reads from its URL (boardViews.ts and backlogNavigationState.ts on the client).
    private static readonly Dictionary<string, string[]> AllowedKeys = new(StringComparer.Ordinal)
    {
        ["board"] = ["view", "group", "priority", "due", "mine", "unassigned", "status", "column", "epic", "blocked"],
        ["backlog"] = ["tab", "q", "priority", "status", "assignee", "readiness", "sort"],
    };
    // Free text is allowed only in the backlog search box; every other value is a short code or id.
    private const string FreeTextKey = "q";

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex CodeValue();

    public static string? NormalizeScope(string? scope)
    {
        var value = (scope ?? string.Empty).Trim().ToLowerInvariant();
        return AllowedKeys.ContainsKey(value) ? value : null;
    }

    /// <summary>
    /// Keeps only the page's own keys with plausible values, first occurrence wins, sorted so equal views compare
    /// equal. Returns null when the result would be too long.
    /// </summary>
    public static string? NormalizeQuery(string scope, string? raw)
    {
        var allowed = AllowedKeys[scope];
        var kept = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (raw ?? string.Empty).TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
                continue;
            if (Decode(part[..separator]) is not { } key || Decode(part[(separator + 1)..]) is not { } decoded)
                continue;
            var value = decoded.Trim();
            if (!allowed.Contains(key) || kept.ContainsKey(key) || value.Length == 0 || value.Length > MaxValueLength)
                continue;
            if (key != FreeTextKey && !CodeValue().IsMatch(value))
                continue;
            kept[key] = value;
        }
        var query = string.Join('&', kept.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return query.Length <= MaxQueryLength ? query : null;
    }

    /// <summary>
    /// URL-decodes one key or value. Uri.UnescapeDataString does not throw on broken input: it leaves bad or
    /// incomplete escapes as they are, so a decoded value that still contains '%' is rejected (searching for a
    /// literal percent sign is not supported in a saved view).
    /// </summary>
    private static string? Decode(string raw)
    {
        if (Regex.IsMatch(raw, "%(?![0-9A-Fa-f]{2})"))
            return null;
        var decoded = Uri.UnescapeDataString(raw.Replace('+', ' '));
        return decoded.Contains('�') || decoded.Contains('%') ? null : decoded;
    }

    public static string? ValidateName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return "View name is required.";
        return trimmed.Length > MaxNameLength ? $"View name can be at most {MaxNameLength} characters." : null;
    }
}
