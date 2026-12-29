using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public static class SupportTicketWritePolicy
{
    public const string InternalMarker = "[[INTERNAL_NOTE]]";
    private const int MaxIdempotencyKeyLength = 128;

    public static bool HasLegacyMarker(string? content) => content?.Contains(InternalMarker, StringComparison.OrdinalIgnoreCase) == true;
    public static string? Status(string? value) => Normalize(value, ["open", "in-progress", "resolved", "closed", "completed", "reopened"]);
    public static string? Priority(string? value) => Normalize(value, ["low", "medium", "high", "critical"]);

    /// <summary>A usable Idempotency-Key is 1 to 128 printable ASCII characters without spaces.</summary>
    public static bool IsValidIdempotencyKey(string key) =>
        key.Length is >= 1 and <= MaxIdempotencyKeyLength && key.All(c => c is >= '!' and <= '~');

    private static string? Normalize(string? value, string[] allowed)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return allowed.Contains(normalized) ? normalized : null;
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Hash the normalized, persisted fields. Never retain raw request bodies in receipts.
    public static string PayloadHash(CreateSupportTicketRequest request) => Hash(JsonSerializer.Serialize(new
    {
        title = request.Title,
        description = request.Description,
        priority = request.Priority,
        toDepartment = request.ToDepartment
    }));
}

public sealed record SupportTicketCreateWrite(int TicketId, bool Replayed = false, bool Conflict = false);
public sealed class SupportTicketConcurrencyException : Exception { }
public sealed class SupportTicketReceiptUnavailableException : Exception { }
