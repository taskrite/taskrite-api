using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HttpOverrides;

namespace TaskRite.Api.Extensions;

/// <summary>Trusted reverse proxies and the origins that may call the API from a browser.</summary>
public static class NetworkExtensions
{
    public static IServiceCollection AddTaskRiteForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Some trusted edges expose the original visitor in a single dedicated header.
            // Trust checks still apply to the immediate peer; Docker NAT is not proof of edge identity.
            var forwardedForHeader = configuration["ReverseProxy:ForwardedForHeaderName"];
            if (!string.IsNullOrWhiteSpace(forwardedForHeader))
                options.ForwardedForHeaderName = forwardedForHeader.Trim();
            options.ForwardLimit = Math.Clamp(configuration.GetValue<int?>("ReverseProxy:ForwardLimit") ?? 1, 1, 5);
            // A visitor can lengthen X-Forwarded-For, which a proxy appends to, but not the header the proxy sets itself.
            // Requiring equal lengths would let such a visitor hide behind the proxy's address. Entries are read from the
            // trusted end, so the added ones are never used.
            options.RequireHeaderSymmetry = false;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var proxy in configuration.GetSection("ReverseProxy:TrustedProxies").Get<string[]>() ?? Array.Empty<string>())
            {
                if (IPAddress.TryParse(proxy, out var address))
                {
                    options.KnownProxies.Add(address);
                }
            }

            foreach (var network in configuration.GetSection("ReverseProxy:TrustedNetworks").Get<string[]>() ?? Array.Empty<string>())
            {
                if (TryParseCidr(network, out var prefix, out var prefixLength))
                {
                    options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, prefixLength));
                }
            }

            if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
            {
                options.KnownProxies.Add(IPAddress.Loopback);
                options.KnownProxies.Add(IPAddress.IPv6Loopback);
            }
        });

        return services;
    }

    public static IServiceCollection AddTaskRiteCorsPolicy(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configuredCorsOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
        var allowedFrontendOrigins = configuredCorsOrigins
            .Concat(new[]
            {
                configuration["App:Url"],
                configuration["App:FrontendBaseUrl"]
            })
            .Concat(environment.IsDevelopment()
                ? new[] { "http://localhost:3000", "https://localhost:3000", "http://127.0.0.1:3000" }
                : Array.Empty<string>())
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Select(origin => origin!)
            .Where(origin => environment.IsDevelopment() || Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        services.AddCors(options =>
        {
            options.AddPolicy("AllowFrontend", policy =>
            {
                policy.WithOrigins(allowedFrontendOrigins)
                      .AllowAnyHeader()
                      .AllowAnyMethod()
                      .WithExposedHeaders("Retry-After", "Support-Reply-Idempotency")
                      .AllowCredentials();
            });
        });

        return services;
    }

    private static bool TryParseCidr(string? value, out IPAddress prefix, out int prefixLength)
    {
        prefix = IPAddress.None;
        prefixLength = 0;

        var parts = value?.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts?.Length != 2
            || !IPAddress.TryParse(parts[0], out var parsedPrefix)
            || !int.TryParse(parts[1], out prefixLength))
        {
            return false;
        }

        prefix = parsedPrefix;
        var maxLength = prefix.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        return prefixLength >= 0 && prefixLength <= maxLength;
    }
}
