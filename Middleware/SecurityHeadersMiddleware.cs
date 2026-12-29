namespace TaskRite.Api.Middleware;

// Baseline browser hardening for every API response. The API serves JSON and files, never HTML pages,
// so the CSP denies all subresources. Framing is limited to the configured frontend so file previews keep working.
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _contentSecurityPolicy;

    public SecurityHeadersMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        var frameAncestors = new[] { configuration["App:FrontendBaseUrl"], configuration["App:Url"] }
            .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : null)
            .Where(origin => origin is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _contentSecurityPolicy = "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'self'"
            + (frameAncestors.Length > 0 ? " " + string.Join(' ', frameAncestors) : string.Empty);
    }

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        // Controllers may override these with stricter values; only fill in what is missing.
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("Referrer-Policy", "no-referrer");
        headers.TryAdd("Content-Security-Policy", _contentSecurityPolicy);
        headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=(), payment=()");
        headers.TryAdd("Cross-Origin-Opener-Policy", "same-origin");
        return _next(context);
    }
}
