using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaskRite.Api.Application.Chat;

public sealed record DurableChatResult(int MessageId, bool Replayed, int[] MentionUserIds, bool OutboxCaptured = false);
public sealed class DurableChatException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
public static class DurableChatProtocol
{
    public sealed record Selection(bool UseDurable, int Status = 0, string? Code = null);
    public static Selection Select(string? flag, int? version, string? key)
    {
        if (version is not null and not 1)
            return new(false, 400, "chat_version_invalid");
        if (flag is not null && !bool.TryParse(flag, out _))
            return new(false, 503, "chat_capability_invalid");
        bool enabled = bool.TryParse(flag, out var value) && value;
        if (version == 1 && !enabled)
            return new(false, 503, "chat_durable_disabled");
        if (version == 1 && key is null)
            return new(false, 400, "chat_key_required");
        if (!enabled || key is null)
            return new(false);
        if (!ValidKey(key))
            return new(false, 400, "chat_key_invalid");
        return new(true);
    }
    public static bool ValidKey(string key) => key.Length is >= 1 and <= 128 && key.All(c => c is >= '!' and <= '~');
    public static byte[] KeyBytes(string key)
    {
        if (!ValidKey(key))
            throw new DurableChatException(400, "chat_key_invalid");
        return Encoding.ASCII.GetBytes(key);
    }
    public static byte[] Fingerprint(string body, int? reply, int? fileId, int[] mentions) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Kind = fileId.HasValue ? "cdn_file" : "body", Body = fileId.HasValue ? null : body, Reply = reply, FileId = fileId, Mentions = mentions.Order().ToArray() }));
}
