namespace TaskRite.Api.Application.SupportOperations;

/// <summary>A refused support operation: the HTTP status to answer with and a stable error code.</summary>
public sealed class SupportOperationException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
}
