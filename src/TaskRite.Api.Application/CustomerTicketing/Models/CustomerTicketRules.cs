namespace TaskRite.Api.Application.CustomerTicketing.Models;

/// <summary>Allowed values and size limits of customer tickets.</summary>
public static class CustomerTicketRules
{
    public static readonly string[] Statuses = { "open", "waiting-on-operations", "waiting-on-customer", "resolved", "closed" };
    public static readonly string[] Priorities = { "low", "medium", "high", "critical" };
    public static readonly string[] Views = { "open", "mine", "unassigned", "needs-reply", "waiting-on-customer", "resolved", "all" };
    public static readonly string[] Sorts = { "recent", "oldest", "priority" };

    public const int SubjectMax = 200;
    public const int BodyMax = 8000;
    public const int CompanyNameMax = 200;
    public const int ContactNameMax = 150;
    public const int EmailMax = 254;
    public const int PhoneMax = 40;
    public const int NotesMax = 2000;
    public const int SearchMax = 120;
    public const int PageSizeMax = 100;

    public static string? NormalizeStatus(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized != null && Statuses.Contains(normalized) ? normalized : null;
    }

    public static string? NormalizePriority(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized != null && Priorities.Contains(normalized) ? normalized : null;
    }

    /// <summary>Trimmed search text cut to the longest accepted length; null when there is nothing to search for.</summary>
    public static string? NormalizeSearch(string? value)
    {
        var search = value?.Trim();
        if (string.IsNullOrEmpty(search))
            return null;
        return search.Length > SearchMax ? search[..SearchMax] : search;
    }

    public static bool LooksLikeEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        var at = trimmed.IndexOf('@');
        return at > 0 && at == trimmed.LastIndexOf('@') && trimmed.IndexOf('.', at) > at + 1 && !trimmed.EndsWith('.') && !trimmed.Contains(' ');
    }

    /// <summary>A blank value means "not given" and yields null; returns false only for an unknown status.</summary>
    public static bool TryNormalizeOptionalStatus(string? value, out string? status)
    {
        status = NormalizeStatus(value);
        return status != null || string.IsNullOrWhiteSpace(value);
    }

    /// <summary>A blank value means "not given" and yields null; returns false only for an unknown priority.</summary>
    public static bool TryNormalizeOptionalPriority(string? value, out string? priority)
    {
        priority = NormalizePriority(value);
        return priority != null || string.IsNullOrWhiteSpace(value);
    }

    /// <summary>The first problem with a new message as text for the caller; null when it can be sent. Files alone are enough.</summary>
    public static string? FindMessageProblem(string messageBody, int attachmentCount)
    {
        if (string.IsNullOrWhiteSpace(messageBody) && attachmentCount == 0)
            return "MessageBody is required.";
        return messageBody.Length > BodyMax ? $"MessageBody must be at most {BodyMax} characters." : null;
    }

    /// <summary>The first problem with a customer's details as text for the caller; null when they can be stored.</summary>
    public static string? FindCustomerProblem(string? companyName, string? contactName, string? contactEmail, string? contactPhone, string? notes)
    {
        if (string.IsNullOrWhiteSpace(companyName) || string.IsNullOrWhiteSpace(contactName) || string.IsNullOrWhiteSpace(contactEmail))
            return "CompanyName, ContactName and ContactEmail are required.";
        if (companyName.Trim().Length > CompanyNameMax)
            return $"CompanyName must be at most {CompanyNameMax} characters.";
        if (contactName.Trim().Length > ContactNameMax)
            return $"ContactName must be at most {ContactNameMax} characters.";
        if (contactEmail.Trim().Length > EmailMax || !LooksLikeEmail(contactEmail))
            return "ContactEmail is invalid.";
        if ((contactPhone?.Trim().Length ?? 0) > PhoneMax)
            return $"ContactPhone must be at most {PhoneMax} characters.";
        if ((notes?.Trim().Length ?? 0) > NotesMax)
            return $"Notes must be at most {NotesMax} characters.";
        return null;
    }
}
