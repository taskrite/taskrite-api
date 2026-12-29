using System.Text.Json;

namespace TaskRite.Api.Infrastructure.Chat;

public static class GroupActivityContent
{
    public static bool IsReserved(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || !content.TrimStart().StartsWith("{"))
            return false;
        try
        {
            using var document = JsonDocument.Parse(content);
            foreach (var property in document.RootElement.EnumerateObject())
                if (string.Equals(property.Name, "type", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && string.Equals(property.Value.GetString(), "group_activity", StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        catch (JsonException) { }
        return false;
    }
}
