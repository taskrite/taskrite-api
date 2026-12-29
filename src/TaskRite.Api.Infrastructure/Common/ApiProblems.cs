using System.Diagnostics;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace TaskRite.Api.Infrastructure.Common;

/// <summary>
/// RFC 7807 problem body. The legacy <c>message</c> / <c>error</c> and optional <c>code</c> members stay on the
/// wire so existing clients keep working; <c>type</c>, <c>title</c>, <c>status</c>, <c>detail</c> and
/// <c>traceId</c> are the standard members every API error now carries.
/// </summary>
public sealed class ApiProblemDetails : ProblemDetails
{
    [JsonPropertyName("code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(10)]
    public string? Code { get; init; }

    [JsonPropertyName("traceId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(11)]
    public string? TraceId { get; init; }

    [JsonPropertyName("message"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(12)]
    public string? Message { get; init; }

    [JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(13)]
    public string? Error { get; init; }
}

/// <summary>Builds the single error contract used by every API error response.</summary>
public static class ApiProblems
{
    public const string ContentType = "application/problem+json";

    private sealed record Kind(string Slug, string Title);

    private static readonly Dictionary<int, Kind> Kinds = new()
    {
        [StatusCodes.Status400BadRequest] = new("validation-failed", "The request could not be validated."),
        [StatusCodes.Status401Unauthorized] = new("unauthorized", "Authentication is required."),
        [StatusCodes.Status403Forbidden] = new("forbidden", "You do not have permission to perform this action."),
        [StatusCodes.Status404NotFound] = new("not-found", "The resource was not found."),
        [StatusCodes.Status409Conflict] = new("conflict", "The request conflicts with the current state."),
        [StatusCodes.Status428PreconditionRequired] = new("precondition-required", "A current record revision is required."),
        [StatusCodes.Status429TooManyRequests] = new("too-many-requests", "Too many requests."),
        [StatusCodes.Status500InternalServerError] = new("server-error", "An unexpected error occurred."),
        [StatusCodes.Status503ServiceUnavailable] = new("service-unavailable", "The service is temporarily unavailable."),
    };

    // Placeholder texts controllers used to pass; they carry no information, so the title replaces them.
    private static readonly HashSet<string> GenericMessages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Forbidden", "Not found", "Not Found", "Server error", "Internal server error", "Unauthorized", "Conflict",
        "Invalid request", "Invalid request.", "Invalid request data.", "Invalid token.", "Resource not found.",
        "Too many requests",
    };

    public static string Title(int status) => KindFor(status).Title;

    /// <summary>Returns the caller's message when it is specific, otherwise the title for the status.</summary>
    public static string PublicMessage(int status, string? message)
        => string.IsNullOrWhiteSpace(message) || GenericMessages.Contains(message.Trim()) ? Title(status) : message;

    public static ApiProblemDetails Create(
        int status,
        string? message,
        HttpContext? context,
        string? code = null,
        bool useErrorMember = false)
    {
        var text = PublicMessage(status, message);
        return new ApiProblemDetails
        {
            Type = $"urn:taskrite:problem:{KindFor(status).Slug}",
            Title = Title(status),
            Status = status,
            Detail = text,
            Instance = InstanceOf(context),
            Code = code,
            TraceId = Activity.Current?.Id ?? context?.TraceIdentifier,
            Message = useErrorMember ? null : text,
            Error = useErrorMember ? text : null,
        };
    }

    // Route values can carry secrets (/api/verify/{token}), so the route template is reported when there is one.
    private static string? InstanceOf(HttpContext? context)
        => (context?.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText is { Length: > 0 } template
            ? "/" + template.TrimStart('/')
            : context?.Request.Path.Value;

    private static Kind KindFor(int status)
        => Kinds.TryGetValue(status, out var kind) ? kind : status >= 500 ? Kinds[500] : Kinds[400];
}
