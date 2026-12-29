namespace TaskRite.Api.Controllers;

/// <summary>
/// Browser rules shared by the user and admin sign-in: which origins may use the refresh cookie and how that cookie is scoped.
/// </summary>
internal sealed class BrowserSessionPolicy(HttpRequest request, IConfiguration configuration, IWebHostEnvironment environment)
{
    private static readonly string[] DevelopmentOrigins = { "http://localhost:3000", "https://localhost:3000", "http://127.0.0.1:3000" };

    /// <summary>
    /// Refresh and logout act on a cookie the browser sends by itself, so a foreign page must not be able to trigger them.
    /// Requests without an Origin header pass unless the browser marks them as cross-site.
    /// </summary>
    public bool AllowsTokenMutation()
    {
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin) && IsExplicitCrossSiteFetch())
            return false;
        if (string.IsNullOrWhiteSpace(origin))
            return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            && (IsSameOrigin(originUri) || IsAllowedFrontend(origin));
    }

    public CookieOptions PersistentCookie(string path, TimeSpan lifetime)
    {
        var options = CookieScope(path);
        options.HttpOnly = true;
        options.MaxAge = lifetime;
        options.Expires = DateTimeOffset.UtcNow.Add(lifetime);
        options.IsEssential = true;
        return options;
    }

    /// <summary>The attributes a cookie must be deleted with to match the one that was set.</summary>
    public CookieOptions CookieScope(string path) => new()
    {
        Path = path,
        Secure = UsesSecureCookies(),
        SameSite = SameSite()
    };

    private bool UsesSecureCookies() => environment.IsProduction() || request.IsHttps;

    private SameSiteMode SameSite()
    {
        // Browsers drop SameSite=None cookies that are not Secure, which silently logged users out on
        // reload over plain HTTP (local dev, or TLS terminated before the API). The web app and API share a
        // site (app./api.example.com, or 127.0.0.1 locally), so Lax is still sent on refresh there.
        return UsesSecureCookies() && IsTrustedCrossOriginFrontend() ? SameSiteMode.None : SameSiteMode.Lax;
    }

    private bool IsTrustedCrossOriginFrontend()
    {
        var origin = request.Headers.Origin.ToString();
        return !string.IsNullOrWhiteSpace(origin)
            && Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            && IsAllowedFrontend(origin)
            && !IsSameOrigin(originUri);
    }

    private bool IsExplicitCrossSiteFetch()
        => request.Headers.TryGetValue("Sec-Fetch-Site", out var value)
            && value.Any(item => string.Equals(item, "cross-site", StringComparison.OrdinalIgnoreCase));

    private bool IsSameOrigin(Uri origin)
        => origin.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Scheme.Equals(request.Scheme, StringComparison.OrdinalIgnoreCase)
            && origin.Port == (request.Host.Port ?? DefaultPort(request.Scheme));

    private bool IsAllowedFrontend(string origin)
    {
        var configured = (configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
            .Concat(new[] { configuration["App:Url"], configuration["App:FrontendBaseUrl"] })
            .Concat(environment.IsDevelopment() ? DevelopmentOrigins : Array.Empty<string>());
        return configured
            .Where(allowed => !string.IsNullOrWhiteSpace(allowed))
            .Select(allowed => allowed!.TrimEnd('/'))
            .Contains(origin.TrimEnd('/'), StringComparer.OrdinalIgnoreCase);
    }

    private static int DefaultPort(string scheme)
        => scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80;
}
