namespace TaskRite.Api.Application.CustomerTicketing;

/// <summary>
/// The address of a customer's portal page. The web client builds it, because only the client still has the access key;
/// the server checks it before it goes out in a TaskRite e-mail.
/// </summary>
public static class CustomerPortalLink
{
    private const string PagePath = "/customer-portal/";

    /// <summary>True when the link is this installation's portal page, opened with the key behind the stored hash.</summary>
    public static bool Opens(Uri link, string frontendBaseUrl, string? accessKeyHash)
    {
        if (string.IsNullOrEmpty(accessKeyHash) || !IsOnFrontend(link, frontendBaseUrl))
            return false;
        if (!link.AbsolutePath.StartsWith(PagePath, StringComparison.Ordinal))
            return false;
        var accessKey = link.AbsolutePath[PagePath.Length..];
        return string.Equals(CustomerPortalAccessKey.Hash(accessKey), accessKeyHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOnFrontend(Uri link, string frontendBaseUrl)
        => Uri.TryCreate(frontendBaseUrl, UriKind.Absolute, out var frontend)
            && Uri.Compare(link, frontend, UriComponents.SchemeAndServer | UriComponents.UserInfo, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
            && link.Query.Length == 0
            && link.Fragment.Length == 0;
}
