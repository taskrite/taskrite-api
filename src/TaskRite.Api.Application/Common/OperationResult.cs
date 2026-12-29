namespace TaskRite.Api.Application.Common;

public sealed class OperationResult
{
    private OperationResult(bool succeeded, OperationErrorType errorType, string? message, string? code = null)
    {
        Succeeded = succeeded;
        ErrorType = errorType;
        Message = message;
        Code = code;
    }

    public bool Succeeded { get; }
    public OperationErrorType ErrorType { get; }
    public string? Message { get; }
    public string? Code { get; }

    public static OperationResult PreconditionRequired(string message, string? code = null) => new(false, OperationErrorType.PreconditionRequired, message, code);
    public static OperationResult ServiceUnavailable(string message) => new(false, OperationErrorType.ServiceUnavailable, message);
    public static OperationResult Success() => new(true, OperationErrorType.None, null);
    public static OperationResult Success(string? message) => new(true, OperationErrorType.None, message);
    public static OperationResult Unauthorized(string? message = null) => new(false, OperationErrorType.Unauthorized, message);
    public static OperationResult Forbidden(string? message = null) => new(false, OperationErrorType.Forbidden, message);
    public static OperationResult NotFound(string? message = null) => new(false, OperationErrorType.NotFound, message);
    public static OperationResult Conflict(string? message = null, string? code = null) => new(false, OperationErrorType.Conflict, message, code);
    public static OperationResult TooManyRequests(string? message = null) => new(false, OperationErrorType.TooManyRequests, message);
    public static OperationResult Validation(string message, string? code = null) => new(false, OperationErrorType.Validation, message, code);
    public static OperationResult Unexpected(string? message = null) => new(false, OperationErrorType.Unexpected, message);

    /// <summary>The same failure as the result of an operation that would have returned a <typeparamref name="T"/>.</summary>
    public OperationResult<T> ToFailure<T>() => Succeeded
        ? throw new InvalidOperationException("A successful result has no failure to convert.")
        : OperationResult<T>.Failure(ErrorType, Message, Code);
}

public sealed class OperationResult<T>
{
    private OperationResult(bool succeeded, T? value, OperationErrorType errorType, string? message, string? code = null)
    {
        Succeeded = succeeded;
        Value = value;
        ErrorType = errorType;
        Message = message;
        Code = code;
    }

    public bool Succeeded { get; }
    public T? Value { get; }
    public OperationErrorType ErrorType { get; }
    public string? Message { get; }
    public string? Code { get; }

    public static OperationResult<T> PreconditionRequired(string message, string? code = null) => new(false, default, OperationErrorType.PreconditionRequired, message, code);
    public static OperationResult<T> ServiceUnavailable(string message) => new(false, default, OperationErrorType.ServiceUnavailable, message);
    public static OperationResult<T> Success(T value) => new(true, value, OperationErrorType.None, null);
    public static OperationResult<T> Unauthorized(string? message = null) => new(false, default, OperationErrorType.Unauthorized, message);
    public static OperationResult<T> Forbidden(string? message = null) => new(false, default, OperationErrorType.Forbidden, message);
    public static OperationResult<T> NotFound(string? message = null) => new(false, default, OperationErrorType.NotFound, message);
    public static OperationResult<T> Conflict(string? message = null, string? code = null) => new(false, default, OperationErrorType.Conflict, message, code);
    public static OperationResult<T> TooManyRequests(string? message = null) => new(false, default, OperationErrorType.TooManyRequests, message);
    public static OperationResult<T> Validation(string message) => new(false, default, OperationErrorType.Validation, message);
    public static OperationResult<T> Unexpected(string? message = null) => new(false, default, OperationErrorType.Unexpected, message);
    public static OperationResult<T> Validation(string message, T? value, string? code = null) => new(false, value, OperationErrorType.Validation, message, code);

    internal static OperationResult<T> Failure(OperationErrorType errorType, string? message, string? code) => new(false, default, errorType, message, code);

    /// <summary>The same failure as the result of an operation that would have returned a <typeparamref name="TOther"/>.</summary>
    public OperationResult<TOther> ToFailure<TOther>() => Succeeded
        ? throw new InvalidOperationException("A successful result has no failure to convert.")
        : OperationResult<TOther>.Failure(ErrorType, Message, Code);
}
