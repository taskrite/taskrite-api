using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common.Models;

namespace TaskRite.Api.Controllers;

/// <summary>
/// Turns a <see cref="ChatResult{T}"/> into the responses chat clients rely on: <c>{ "error": ... }</c> when there
/// is a message, and the framework's own answer for that status when there is none.
/// </summary>
internal static class ChatResultMapper
{
    public static IActionResult ToActionResult<T>(this ControllerBase controller, ChatResult<T> result)
        => result.Error is { } error ? controller.ToActionResult(error) : controller.Ok(result.Value);

    public static IActionResult ToActionResult(this ControllerBase controller, ChatError error)
    {
        if (error.Message is null)
        {
            return error.Kind switch
            {
                ChatErrorKind.Invalid => controller.BadRequest(),
                ChatErrorKind.Unauthorized => controller.Unauthorized(),
                ChatErrorKind.Forbidden => controller.Forbid(),
                ChatErrorKind.NotFound => controller.NotFound(),
                _ => controller.StatusCode((int)error.Kind)
            };
        }

        var body = new ErrorBodyDto { error = error.Message };
        return error.Kind switch
        {
            ChatErrorKind.Invalid => controller.BadRequest(body),
            ChatErrorKind.NotFound => controller.NotFound(body),
            ChatErrorKind.Conflict => controller.Conflict(body),
            _ => controller.StatusCode((int)error.Kind, body)
        };
    }
}
