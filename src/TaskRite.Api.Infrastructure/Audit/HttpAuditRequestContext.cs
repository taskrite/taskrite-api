using Microsoft.AspNetCore.Http;
using TaskRite.Api.Application.Audit;

namespace TaskRite.Api.Infrastructure.Audit;

public sealed class HttpAuditRequestContext : IAuditRequestContext
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpAuditRequestContext(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public AuditRequestContextSnapshot GetCurrent()
    {
        var context = _httpContextAccessor.HttpContext;
        var correlationId = context?.Request.Headers.TryGetValue("X-Correlation-ID", out var correlation) == true && !string.IsNullOrWhiteSpace(correlation.ToString())
            ? correlation.ToString()
            : context?.TraceIdentifier;

        // ForwardedHeadersMiddleware resolves the client first; never trust raw request headers here.
        var clientAddress = context?.Connection.RemoteIpAddress;
        if (clientAddress?.IsIPv4MappedToIPv6 == true)
            clientAddress = clientAddress.MapToIPv4();

        return new AuditRequestContextSnapshot(
            clientAddress?.ToString(),
            context?.Request.Headers["User-Agent"].ToString(),
            correlationId,
            context?.TraceIdentifier,
            context?.Connection.RemotePort);
    }
}


