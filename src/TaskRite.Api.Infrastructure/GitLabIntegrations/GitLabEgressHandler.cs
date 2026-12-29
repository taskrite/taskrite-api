using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Common;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabEgressHandler(IGitLabEgressPolicy policy) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var validation = await policy.ValidateAsync(request.RequestUri?.AbsoluteUri, cancellationToken: cancellationToken);
        if (!validation.IsAllowed)
            throw new OutboundEgressPolicyException();
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            // Do not follow or expose a remote redirect, even to another public host.
            // PRIVATE-TOKEN must never be forwarded to a different origin.
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                response.Dispose();
                throw new OutboundEgressPolicyException();
            }

            return response;
        }
        catch (OutboundEgressPolicyException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            throw new HttpRequestException("GitLab outbound request failed.");
        }
    }
}

public static class GitLabHttpMessageHandlerFactory
{
    // Room for the diff of a very large merge request, but not for a reply that would exhaust the memory.
    private const int MaxResponseBytes = 32 * 1024 * 1024;

    public static HttpMessageHandler Create(IServiceProvider services)
    {
        var policy = services.GetRequiredService<IGitLabEgressPolicy>();
        var resolver = services.GetRequiredService<IOutboundDnsResolver>();
        var handler = OutboundHttpMessageHandlerFactory.Create(() => policy.NetworkOptions, resolver);
        // Preserve the pre-existing explicit development-only certificate diagnostic.
        // ConfigurationGuard still rejects it outside Development.
        if (services.GetService<IHostEnvironment>()?.IsDevelopment() == true &&
            services.GetRequiredService<IConfiguration>().GetValue<bool>("GitLab:AllowUnsafeCertificateValidation"))
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    public static IServiceCollection AddTaskRiteGitLabHttpClient(this IServiceCollection services)
    {
        services.AddTransient<GitLabEgressHandler>();
        services.AddHttpClient("GitLab", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.MaxResponseContentBufferSize = MaxResponseBytes;
            })
            .ConfigurePrimaryHttpMessageHandler(Create)
            .AddHttpMessageHandler<GitLabEgressHandler>()
            .RedactLoggedHeaders(_ => true)
            .RemoveAllLoggers();
        return services;
    }
}
