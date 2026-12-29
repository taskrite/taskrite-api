namespace TaskRite.Api.Application.Common;

public enum OperationErrorType
{
    None,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    TooManyRequests,
    Validation,
    PreconditionRequired,
    ServiceUnavailable,
    /// <summary>Unexpected server-side failure (e.g. SQL/schema error). Maps to HTTP 500, never to a reload-required 409.</summary>
    Unexpected
}


