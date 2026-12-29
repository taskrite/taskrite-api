using System.Text.Json;

namespace TaskRite.Api.Infrastructure.Chat;

// Chat transports work-item references. Metadata comes from an authorized endpoint.
public static class TaskShareContent
{
    public static string? ReferenceOnly(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || !content.TrimStart().StartsWith("{"))
            return content;
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (!TryGet(root, "type", out var type) || type.ValueKind != JsonValueKind.String)
                return content;
            if (string.Equals(type.GetString(), "task", StringComparison.OrdinalIgnoreCase))
                return TryReadId(root, "task", "taskId", out var taskId)
                    ? TaskReference(taskId)
                    : "[Task]";
            if (string.Equals(type.GetString(), "support_ticket", StringComparison.OrdinalIgnoreCase))
                return TryReadId(root, "ticket", "id", out var ticketId)
                    ? TicketReference(ticketId)
                    : "[Ticket]";
            return content;
        }
        catch (JsonException) { return content; }
    }

    public static string TaskReference(int taskId) =>
        JsonSerializer.Serialize(new { type = "task", task = new { taskId, referenceOnly = true } });

    public static string TicketReference(int ticketId) =>
        ticketId > 0 ? JsonSerializer.Serialize(new { type = "support_ticket", ticket = new { id = ticketId, referenceOnly = true } }) : "[Ticket]";

    private static bool TryReadId(JsonElement root, string itemName, string idName, out int id)
    {
        id = 0;
        return TryGet(root, itemName, out var item) && TryGet(item, idName, out var property)
            && (property.ValueKind == JsonValueKind.Number ? property.TryGetInt32(out id) : int.TryParse(property.ToString(), out id))
            && id > 0;
    }

    private static bool TryGet(JsonElement value, string name, out JsonElement result)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    result = property.Value;
                    return true;
                }

        result = default;
        return false;
    }
}
