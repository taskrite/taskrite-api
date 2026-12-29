using System.IO.Compression;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.ResponseCompression;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Serialization;

namespace TaskRite.Api.Extensions;

/// <summary>Controllers, JSON, request size limits and response compression.</summary>
public static class HttpExtensions
{
    private const long MaxRequestBodyBytes = 70_000_000;

    public static IMvcBuilder AddTaskRiteControllers(this IServiceCollection services)
    {
        return services.AddControllers(options =>
        {
            options.MaxModelBindingCollectionSize = 1024;
            options.Conventions.Add(new IdentityRealmConvention());
        }).AddJsonOptions(options =>
        {
            // Keep validation fields, but never return JSON parser exception text.
            options.AllowInputFormatterExceptionMessages = false;
            BusinessTimestampJson.Configure(options.JsonSerializerOptions);
        });
    }

    internal static IServiceCollection AddTaskRiteRequestLimits(this IServiceCollection services, IWebHostBuilder webHost)
    {
        services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = 50 * 1024 * 1024;
            // Files are bounded by MultipartBodyLengthLimit; plain form fields and part headers stay small.
            options.ValueLengthLimit = 4 * 1024 * 1024;
            options.MultipartHeadersLengthLimit = 32 * 1024;
        });
        services.Configure<IISServerOptions>(options =>
        {
            options.MaxRequestBodySize = MaxRequestBodyBytes;
        });
        webHost.ConfigureKestrel(serverOptions =>
        {
            serverOptions.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });

        return services;
    }

    internal static IServiceCollection AddTaskRiteResponseCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true; // Credential-bearing routes are excluded in the pipeline (BREACH).
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

        return services;
    }

    // Responses carrying tokens/OTP state must not be compressed next to attacker-influenced input (BREACH).
    // The realtime hub is excluded because long-polling/SSE transports must not be buffered.
    private static readonly PathString[] CompressionExcludedPaths =
    {
        new("/api/auth"), new("/api/admin/auth"), new("/api/ForgotPassword"), new("/generalHub")
    };

    internal static bool IsCompressionExcluded(PathString path)
        => CompressionExcludedPaths.Any(excluded => path.StartsWithSegments(excluded, StringComparison.OrdinalIgnoreCase));
}
