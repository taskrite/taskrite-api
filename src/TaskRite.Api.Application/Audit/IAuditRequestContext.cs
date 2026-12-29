namespace TaskRite.Api.Application.Audit;

public interface IAuditRequestContext
{
    AuditRequestContextSnapshot GetCurrent();
}

public sealed record AuditRequestContextSnapshot(
    string? IpAddress,
    string? UserAgent,
    string? CorrelationId,
    string? RequestId,
    int? RemotePort = null);

