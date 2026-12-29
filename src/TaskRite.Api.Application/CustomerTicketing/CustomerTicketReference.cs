using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// Customer-facing ticket references such as <c>CT-7KQ2-M9XD</c>.
/// The code is random (Crockford base32, 8 characters = 40 bits) so customers cannot infer how many
/// tickets a company receives; the prefix is a per-product setting. Database ids stay internal.
/// </summary>
public static class CustomerTicketReference
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const string DefaultPrefix = "CT";
    public const int CodeLength = 8;
    public const int PrefixMinLength = 2;
    public const int PrefixMaxLength = 10;

    public static string NewCode()
    {
        // 256 is a multiple of 32, so "byte % 32" is unbiased.
        var bytes = RandomNumberGenerator.GetBytes(CodeLength);
        var builder = new StringBuilder(CodeLength);
        foreach (var value in bytes)
            builder.Append(Alphabet[value % 32]);
        return builder.ToString();
    }

    public static string Format(string? prefix, string code)
    {
        var safePrefix = NormalizePrefix(prefix) ?? DefaultPrefix;
        return code.Length == CodeLength ? $"{safePrefix}-{code[..4]}-{code[4..]}" : $"{safePrefix}-{code}";
    }

    /// <summary>Uppercases and validates a prefix: 2-10 characters, A-Z and 0-9 only.</summary>
    public static string? NormalizePrefix(string? prefix)
    {
        var value = prefix?.Trim().ToUpperInvariant() ?? "";
        if (value.Length < PrefixMinLength || value.Length > PrefixMaxLength)
            return null;
        foreach (var character in value)
        {
            if (!((character >= 'A' && character <= 'Z') || (character >= '0' && character <= '9')))
                return null;
        }
        return value;
    }

    /// <summary>
    /// Extracts the 8-character code from user input in any form ("CT-7KQ2-M9XD", "7kq2m9xd", "ACME 7KQ2 M9XD").
    /// Applies Crockford's reading rules (O→0, I/L→1). Returns null when the input cannot be a code.
    /// </summary>
    public static string? TryExtractCode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        var compact = new StringBuilder();
        foreach (var raw in input.Trim().ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(raw))
                compact.Append(raw);
        }
        if (compact.Length < CodeLength)
            return null;
        var tail = compact.ToString()[^CodeLength..]
            .Replace('O', '0').Replace('I', '1').Replace('L', '1');
        return tail.All(character => Alphabet.Contains(character)) ? tail : null;
    }

    /// <summary>Tickets created before reference codes existed are addressed by their numeric database id.</summary>
    public static int? TryParseLegacyId(string key)
        => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    /// <summary>
    /// "CT-7KQ2-M9XD Subject" for mails and notifications. Without a reference only the subject is used:
    /// text for customers never falls back to the sequential database id.
    /// </summary>
    public static string WithSubject(string? reference, string subject)
        => string.IsNullOrWhiteSpace(reference) ? subject : $"{reference} {subject}";
}
