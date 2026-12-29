namespace TaskRite.Api.Application.Chat;

/// <summary>Why a chat request was refused. The values are the HTTP status codes chat clients rely on.</summary>
public enum ChatErrorKind
{
    Invalid = 400,
    Unauthorized = 401,
    Forbidden = 403,
    NotFound = 404,
    Conflict = 409,
    Gone = 410,
    Unexpected = 500,
    Unavailable = 503
}

/// <summary>A refused chat request. Without a message the response carries no chat error body.</summary>
public sealed record ChatError(ChatErrorKind Kind, string? Message = null)
{
    public static readonly ChatError Unauthorized = new(ChatErrorKind.Unauthorized);
    public static readonly ChatError Forbidden = new(ChatErrorKind.Forbidden);

    public static ChatError Invalid(string? message = null) => new(ChatErrorKind.Invalid, message);
    public static ChatError NotFound(string? message = null) => new(ChatErrorKind.NotFound, message);
    public static ChatError Conflict(string message) => new(ChatErrorKind.Conflict, message);
    public static ChatError Unavailable(string message) => new(ChatErrorKind.Unavailable, message);
    public static ChatError Unexpected(string message) => new(ChatErrorKind.Unexpected, message);

    /// <summary>The durable message protocol already speaks in status codes and machine-readable codes.</summary>
    public static ChatError FromDurable(int status, string? code) => new((ChatErrorKind)status, code);
}

/// <summary>
/// Outcome of a chat use case: a value or a <see cref="ChatError"/>. Chat has refusals that
/// <see cref="Common.OperationResult{T}"/> cannot express (410, coded 503) and its clients
/// read a plain <c>{ "error": ... }</c> body.
/// </summary>
public sealed class ChatResult<T>
{
    private ChatResult(T? value, ChatError? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }
    public ChatError? Error { get; }

    public static ChatResult<T> Success(T value) => new(value, null);

    public static implicit operator ChatResult<T>(T value) => Success(value);
    public static implicit operator ChatResult<T>(ChatError error) => new(default, error);
}
