using System.Text.Json;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

/// <summary>
/// Reads fields of a GitLab reply. A missing field never throws. The Read methods also accept a value of an
/// unexpected type; the Get methods keep the contract of <see cref="JsonElement"/> and throw on one.
/// </summary>
internal static class GitLabJson
{
    public static JsonElement? ReadObject(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Object ? property : null;

    public static string? ReadString(JsonElement? item, string propertyName)
        => item is { } element && element.TryGetProperty(propertyName, out var property) && property.ValueKind != JsonValueKind.Null
            ? property.ToString()
            : null;

    /// <summary>The value as text whatever its type; JSON null becomes an empty string.</summary>
    public static string? ReadText(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) ? property.ToString() : null;

    public static long ReadInt64(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var property))
            return 0;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var value))
            return value;
        return long.TryParse(property.ToString(), out var parsed) ? parsed : 0;
    }

    public static int? ReadInt32(JsonElement? item, string propertyName)
    {
        if (item is not { } element || !element.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var value))
            return value;
        return int.TryParse(property.ToString(), out var parsed) ? parsed : null;
    }

    public static DateTime? ReadDateTime(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String && property.TryGetDateTime(out var value)
            ? value
            : null;

    public static bool? ReadBoolean(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var property))
            return null;

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(property.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    public static string? GetString(JsonElement? item, string propertyName)
        => item is { } element && element.TryGetProperty(propertyName, out var property) ? property.GetString() : null;

    public static int? GetInt32(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) && property.TryGetInt32(out var value) ? value : null;

    public static DateTime? GetDateTime(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) && property.TryGetDateTime(out var value) ? value : null;

    public static bool GetBoolean(JsonElement item, string propertyName)
        => item.TryGetProperty(propertyName, out var property) && property.GetBoolean();
}
