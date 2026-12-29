using System.Text.RegularExpressions;

namespace TaskRite.Api.Application.Cdn;

/// <summary>
/// Naming rules of the private R2 bucket. The database stores an object as a reference: the prefix <c>r2:</c>
/// followed by its key. References without the prefix are paths in the local storage folder.
/// </summary>
public static class PrivateObjectKey
{
    public const string ReferencePrefix = "r2:";

    private const int MaximumLength = 450;
    private static readonly Regex KeyPattern = new(@"^v1/(cdn|avatars|logos)/[A-Za-z0-9_./-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex BucketPattern = new("^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$", RegexOptions.CultureInvariant);

    public static bool IsReference(string reference) => reference.StartsWith(ReferencePrefix, StringComparison.Ordinal);

    public static string ToReference(string key) => ReferencePrefix + key;

    /// <summary>The key inside a reference. It is not validated yet.</summary>
    public static string FromReference(string reference) => reference[ReferencePrefix.Length..];

    public static bool IsValid(string key)
        => key.Length <= MaximumLength
            && KeyPattern.IsMatch(key)
            && !key.Split('/').Any(part => part is "" or "." or "..");

    /// <summary>Returns the key unchanged, or throws when it could point outside the private areas.</summary>
    public static string Validate(string key)
        => IsValid(key) ? key : throw new InvalidOperationException("Invalid private object key.");

    public static bool IsBucketName(string value) => BucketPattern.IsMatch(value);
}
