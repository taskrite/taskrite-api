using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common;

namespace TaskRite.Api.Controllers;

internal enum ApiErrorResponseShape
{
    Message,
    Error
}

internal static class ApiProblemResults
{
    public static ObjectResult Result(ControllerBase controller, int status, string? message, string? code = null, ApiErrorResponseShape shape = ApiErrorResponseShape.Message)
    {
        var result = new ObjectResult(ApiProblems.Create(status, message, controller.HttpContext, code, shape == ApiErrorResponseShape.Error)) { StatusCode = status };
        result.ContentTypes.Add(ApiProblems.ContentType);
        return result;
    }
}

internal static class ApiResultMapper
{
    public static IActionResult ToActionResult<T>(
        this ControllerBase controller,
        OperationResult<T> result,
        string? notFoundMessage = null,
        string? unauthorizedMessage = null,
        string? forbiddenMessage = null,
        string? validationMessage = null,
        string? serverErrorMessage = null,
        ApiErrorResponseShape errorShape = ApiErrorResponseShape.Message,
        bool forbidWithoutBody = false,
        bool notFoundWithoutBody = false,
        int successStatusCode = StatusCodes.Status200OK,
        bool includeServerErrorDetail = false,
        Func<T?, object?>? successValueFactory = null)
    {
        if (result.Succeeded)
        {
            var responseValue = successValueFactory is null
                ? result.Value
                : successValueFactory(result.Value);

            return successStatusCode == StatusCodes.Status200OK
                ? controller.Ok(responseValue)
                : controller.StatusCode(successStatusCode, responseValue);
        }

        return ToErrorResult(controller, result.ErrorType, result.Message, result.Code, notFoundMessage, unauthorizedMessage,
            forbiddenMessage, validationMessage, serverErrorMessage, errorShape, forbidWithoutBody, notFoundWithoutBody, includeServerErrorDetail);
    }

    public static IActionResult ToActionResult(
        this ControllerBase controller,
        OperationResult result,
        string? notFoundMessage = null,
        string? unauthorizedMessage = null,
        string? forbiddenMessage = null,
        string? validationMessage = null,
        string? serverErrorMessage = null,
        ApiErrorResponseShape errorShape = ApiErrorResponseShape.Message,
        bool forbidWithoutBody = false,
        bool notFoundWithoutBody = false,
        int successStatusCode = StatusCodes.Status204NoContent,
        bool includeServerErrorDetail = false)
    {
        if (result.Succeeded)
        {
            return successStatusCode == StatusCodes.Status204NoContent
                ? controller.NoContent()
                : controller.StatusCode(successStatusCode);
        }

        return ToErrorResult(controller, result.ErrorType, result.Message, result.Code, notFoundMessage, unauthorizedMessage,
            forbiddenMessage, validationMessage, serverErrorMessage, errorShape, forbidWithoutBody, notFoundWithoutBody, includeServerErrorDetail);
    }

    private static IActionResult ToErrorResult(
        ControllerBase controller,
        OperationErrorType errorType,
        string? message,
        string? code,
        string? notFoundMessage,
        string? unauthorizedMessage,
        string? forbiddenMessage,
        string? validationMessage,
        string? serverErrorMessage,
        ApiErrorResponseShape shape,
        bool forbidWithoutBody,
        bool notFoundWithoutBody,
        bool includeServerErrorDetail)
    {
        ObjectResult Problem(int status, string? text, string? publicCode = null)
            => ApiProblemResults.Result(controller, status, text, publicCode, shape);

        return errorType switch
        {
            OperationErrorType.Unauthorized when string.IsNullOrWhiteSpace(unauthorizedMessage) && string.IsNullOrWhiteSpace(message)
                => controller.Unauthorized(),
            OperationErrorType.Unauthorized => Problem(StatusCodes.Status401Unauthorized, message ?? unauthorizedMessage),
            OperationErrorType.Forbidden when forbidWithoutBody => controller.Forbid(),
            OperationErrorType.Forbidden => Problem(StatusCodes.Status403Forbidden, message ?? forbiddenMessage),
            OperationErrorType.NotFound when notFoundWithoutBody => controller.NotFound(),
            OperationErrorType.NotFound => Problem(StatusCodes.Status404NotFound, message ?? notFoundMessage),
            OperationErrorType.Conflict => Problem(StatusCodes.Status409Conflict, message, code),
            OperationErrorType.PreconditionRequired => Problem(StatusCodes.Status428PreconditionRequired, message, code),
            // Capability details are never exposed; only the localized title is returned.
            OperationErrorType.ServiceUnavailable => Problem(StatusCodes.Status503ServiceUnavailable, null),
            OperationErrorType.TooManyRequests => Problem(StatusCodes.Status429TooManyRequests, message),
            OperationErrorType.Validation => Problem(StatusCodes.Status400BadRequest, message ?? validationMessage, code),
            _ => ToServerErrorResult(controller, message ?? serverErrorMessage, includeServerErrorDetail)
        };
    }

    private static IActionResult ToServerErrorResult(ControllerBase controller, string? message, bool includeErrorDetail)
    {
        var problem = ApiProblems.Create(StatusCodes.Status500InternalServerError, includeErrorDetail ? message : null, controller.HttpContext);
        // The legacy 500 body always carried both "message" and "error"; keep both members.
        var body = new ApiProblemDetails
        {
            Type = problem.Type,
            Title = problem.Title,
            Status = problem.Status,
            Detail = problem.Detail,
            Instance = problem.Instance,
            TraceId = problem.TraceId,
            Message = problem.Detail,
            Error = includeErrorDetail ? problem.Detail : string.Empty,
        };
        var result = new ObjectResult(body) { StatusCode = StatusCodes.Status500InternalServerError };
        result.ContentTypes.Add(ApiProblems.ContentType);
        return result;
    }
}
