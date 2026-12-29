using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Extensions;

/// <summary>JWT sign-in and the default authorization policies.</summary>
public static class AuthenticationExtensions
{
    private const string SignalRPath = "[signalr]";

    public static IServiceCollection AddTaskRiteAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var logAuthEvents = configuration.GetValue<bool>("Diagnostics:EnableAuthEventLogging");

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["Jwt:SecretKey"]!)),
                    ValidateIssuer = true,
                    ValidIssuer = configuration["Jwt:Issuer"],
                    ValidateAudience = true,
                    ValidAudience = configuration["Jwt:Audience"],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = CreateJwtEvents(logAuthEvents);
                options.RequireHttpsMetadata = false;
            });

        services.AddAuthorization(options =>
        {
            var normal = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser().RequireAssertion(context => IdentityRealm.IsNormalUser(context.User)).Build();
            options.AddPolicy(IdentityRealm.NormalUserOnly, normal);
            options.AddPolicy(IdentityRealm.SystemAdminOnly, policy => policy
                .RequireAuthenticatedUser().RequireAssertion(context => IdentityRealm.IsSystemAdmin(context.User)));
            options.DefaultPolicy = normal; // Hubs and non-MVC [Authorize] are normal-user by default.
            // Secure by default: an endpoint without [Authorize]/[AllowAnonymous] requires a normal-user JWT.
            // Public protocols (login, OTP, refresh, health, metrics) opt out explicitly.
            options.FallbackPolicy = normal;
        });
        return services;
    }

    private static JwtBearerEvents CreateJwtEvents(bool logAuthEvents)
    {
        ILogger? DiagnosticsLogger(HttpContext context) => logAuthEvents
            ? context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TaskRite.Api.Authentication.JwtBearer")
            : null;

        return new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (IsHubPath(context.HttpContext.Request.Path) && ReadHubToken(context.Request, DiagnosticsLogger(context.HttpContext)) is { } token)
                    context.Token = token;
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                DiagnosticsLogger(context.HttpContext)?.LogDebug("JWT token validated. NameIdentifier={NameIdentifier}",
                    context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? context.Principal?.FindFirst("sub")?.Value);
                var sessions = context.HttpContext.RequestServices.GetRequiredService<IAuthSessionValidator>();
                if (!await sessions.IsActiveAsync(context.Principal, context.HttpContext.RequestAborted))
                    context.Fail("Authentication session expired or revoked.");
            },
            OnAuthenticationFailed = context =>
            {
                DiagnosticsLogger(context.HttpContext)?.LogWarning("JWT authentication failed. FailureType={FailureType}", FailureCode.Of(context.Exception));
                return Task.CompletedTask;
            },
            OnChallenge = context =>
            {
                DiagnosticsLogger(context.HttpContext)?.LogDebug("JWT challenge. TraceId={TraceId}", context.HttpContext.TraceIdentifier);
                return Task.CompletedTask;
            }
        };
    }

    private static bool IsHubPath(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return value.Contains("/generalHub", StringComparison.OrdinalIgnoreCase)
            || value.Contains("/chatHub", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Browsers cannot send headers with a WebSocket, so SignalR passes the token in the query string.</summary>
    private static string? ReadHubToken(HttpRequest request, ILogger? logger)
    {
        var queryToken = request.Query["access_token"].FirstOrDefault();
        logger?.LogDebug("JWT OnMessageReceived. Path={Path}, QueryAccessTokenPresent={QueryAccessTokenPresent}", SignalRPath, !string.IsNullOrEmpty(queryToken));
        if (!string.IsNullOrEmpty(queryToken))
        {
            logger?.LogDebug("JWT token assigned from query string for SignalR connection. Path={Path}", SignalRPath);
            return queryToken;
        }

        const string bearer = "Bearer ";
        var header = request.Headers["Authorization"].FirstOrDefault();
        logger?.LogDebug("JWT authorization header presence checked. Path={Path}, AuthorizationHeaderPresent={AuthorizationHeaderPresent}", SignalRPath, !string.IsNullOrEmpty(header));
        if (string.IsNullOrEmpty(header) || !header.StartsWith(bearer))
        {
            logger?.LogDebug("No JWT token found in query string or Authorization header for SignalR path. Path={Path}", SignalRPath);
            return null;
        }

        logger?.LogDebug("JWT token extracted from Authorization header. Path={Path}", SignalRPath);
        return header[bearer.Length..].Trim();
    }
}
