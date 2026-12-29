using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.Application.Cdn;

namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

/// <summary>Limits, allowed types, keys and client error codes of ticket files.</summary>
public static class CustomerTicketAttachmentRules
{
    /// <summary>CDN module for ticket files. Deliberately not one of the modules /api/cdn serves.</summary>
    public const string Module = CdnModules.CustomerTickets;
    public const int MaxFilesPerMessage = 5;
    public const int MaxPendingPerUploader = 10;
    /// <summary>Hard ceiling of the private storage pipeline, applied even when the plan allows more.</summary>
    public const long HardMaxBytes = CdnUploadPolicy.MaximumFileBytes;
    public const int KeyLength = 24;

    // Error codes returned to clients, which translate them.
    public const string ErrorUnavailable = "attachment_unavailable";
    public const string ErrorType = "attachment_type_not_allowed";
    public const string ErrorContent = "attachment_content_invalid";
    public const string ErrorEmpty = "attachment_empty";
    public const string ErrorFileTooLarge = "attachment_file_too_large";
    public const string ErrorStorageFull = "attachment_storage_full";
    public const string ErrorPendingLimit = "attachment_pending_limit";
    public const string ErrorTooMany = "attachment_too_many";
    public const string ErrorInvalid = "attachment_invalid";

    public static readonly IReadOnlyDictionary<string, string[]> AllowedTypes = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = new[] { "image/jpeg" },
        [".jpeg"] = new[] { "image/jpeg" },
        [".png"] = new[] { "image/png" },
        [".gif"] = new[] { "image/gif" },
        [".webp"] = new[] { "image/webp" },
        [".pdf"] = new[] { "application/pdf" },
        [".txt"] = new[] { "text/plain" },
        [".docx"] = new[] { "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
        [".xlsx"] = new[] { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
    };

    public static string NewKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(KeyLength);
        var builder = new StringBuilder(KeyLength);
        foreach (var value in bytes)
            builder.Append(CustomerTicketReference.Alphabet[value % 32]);
        return builder.ToString();
    }

    public static bool IsKey(string? value) =>
        value is { Length: KeyLength } && value.All(character => CustomerTicketReference.Alphabet.Contains(character));

    public static IReadOnlyCollection<string> NormalizeKeys(IEnumerable<string>? keys) =>
        (keys ?? Array.Empty<string>()).Select(key => key?.Trim().ToUpperInvariant() ?? "").Where(key => key.Length > 0).Distinct().ToArray();
}
