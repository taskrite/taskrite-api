using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.Controllers;

/// <summary>
/// Uploads, downloads, lists and deletes the files of tasks, tickets, chats and products (general).
/// Customer ticket files are not served here; they have their own endpoints.
/// </summary>
[Authorize]
[ApiController]
[Route("api/[controller]")]
public sealed class CdnController : ControllerBase
{
    /// <summary>First bytes of the file that show whether its content matches its type.</summary>
    private const int SignatureLength = 16;

    private readonly ICdnService _cdnService;

    public CdnController(ICdnService cdnService)
    {
        _cdnService = cdnService;
    }

    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CdnUploadPolicy.MaximumFileBytes)]
    public async Task<IActionResult> Upload(
        [FromQuery] int productId,
        [FromQuery] string module = "general",
        [FromQuery] int? entityId = null,
        [FromForm] IFormFile? file = null,
        CancellationToken cancellationToken = default)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new ApiErrorMessageDto { message = "No file selected" });

        var headerBytes = new byte[Math.Min(SignatureLength, (int)file.Length)];
        await using (var readStream = file.OpenReadStream())
        {
            _ = await readStream.ReadAsync(headerBytes.AsMemory(0, headerBytes.Length), cancellationToken);
        }

        return await UploadAsync(new CdnUploadRequest
        {
            ProductId = productId,
            Module = module,
            EntityId = entityId,
            OriginalName = file.FileName,
            MimeType = file.ContentType,
            FileSize = file.Length,
            HeaderBytes = headerBytes,
            WriteToStreamAsync = (stream, token) => file.CopyToAsync(stream, token)
        }, cancellationToken);
    }

    [HttpPost("upload-base64")]
    [Consumes("application/json")]
    [RequestSizeLimit(70_000_000)]
    public async Task<IActionResult> UploadBase64(
        [FromQuery] int productId,
        [FromBody] Base64FileUploadRequestDto request,
        [FromQuery] string module = "general",
        [FromQuery] int? entityId = null,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            return BadRequest(new ApiErrorMessageDto { message = "Request body is required" });
        }

        if (!TryDecodeBase64(request.Base64Data, out var fileBytes))
        {
            return BadRequest(new ApiErrorMessageDto { message = "Invalid base64 data" });
        }

        return await UploadAsync(new CdnUploadRequest
        {
            ProductId = productId,
            Module = module,
            EntityId = entityId,
            OriginalName = request.FileName,
            MimeType = request.MimeType,
            FileSize = fileBytes.LongLength,
            HeaderBytes = fileBytes.Take(SignatureLength).ToArray(),
            WriteToStreamAsync = (stream, token) => stream.WriteAsync(fileBytes, token).AsTask()
        }, cancellationToken);
    }

    [HttpGet("file/{id:int}")]
    public async Task<IActionResult> ServeFile(int id, CancellationToken cancellationToken)
    {
        var result = await _cdnService.StreamDownloadAsync(User.GetUserId(), id, cancellationToken);
        if (!result.Succeeded || result.Value == null)
        {
            return ToErrorResult(result);
        }

        var asciiName = Regex.Replace(result.Value.OriginalName, @"[^\x20-\x7E]", "_");
        var encodedName = Uri.EscapeDataString(result.Value.OriginalName);
        Response.Headers["Content-Disposition"] = $"attachment; filename=\"{asciiName}\"; filename*=UTF-8''{encodedName}";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "private, no-store";
        Response.Headers["Vary"] = "Authorization, X-TaskRite-Account-Id";

        return result.Value.Content != null
            ? File(result.Value.Content, result.Value.MimeType)
            : File(result.Value.Bytes, result.Value.MimeType);
    }

    [HttpGet]
    public async Task<IActionResult> GetFiles(
        [FromQuery] int productId,
        [FromQuery] string? module = null,
        [FromQuery] int? entityId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _cdnService.GetFilesAsync(User.GetUserId(), productId, module, entityId, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteFile(int id, [FromQuery] int productId, CancellationToken cancellationToken)
    {
        var result = await _cdnService.DeleteAsync(User.GetUserId(), id, productId, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    private async Task<IActionResult> UploadAsync(CdnUploadRequest upload, CancellationToken cancellationToken)
    {
        if (!TryReadIdempotencyKey(out var uploadRequestId))
            return BadRequest(new ApiErrorMessageDto { message = "Invalid upload idempotency key." });

        upload.UploadRequestId = uploadRequestId;
        var result = await _cdnService.UploadAsync(User.GetUserId(), upload, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);
    }

    /// <summary>The key is optional: a missing header gives null. Returns false when the header is not a usable GUID.</summary>
    private bool TryReadIdempotencyKey(out Guid? key)
    {
        key = null;
        var value = Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
            return false;
        key = id;
        return true;
    }

    private static bool TryDecodeBase64(string input, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var normalized = input.Trim();
        var commaIndex = normalized.IndexOf(',');
        if (normalized.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIndex >= 0)
        {
            normalized = normalized[(commaIndex + 1)..];
        }

        try
        {
            bytes = Convert.FromBase64String(normalized);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private IActionResult ToErrorResult<T>(OperationResult<T> result)
    {
        return result.ErrorType switch
        {
            OperationErrorType.Unauthorized => Unauthorized(new ApiErrorMessageDto { message = result.Message ?? "Unauthorized" }),
            OperationErrorType.Forbidden => StatusCode(403, new ApiErrorMessageDto { message = result.Message ?? "Forbidden" }),
            OperationErrorType.NotFound => NotFound(string.IsNullOrWhiteSpace(result.Message) ? null : new ApiErrorMessageDto { message = result.Message }),
            OperationErrorType.Conflict => Conflict(new ApiErrorMessageDto { message = result.Message ?? "Conflict" }),
            OperationErrorType.Validation => BadRequest(new ApiErrorMessageDto { message = result.Message ?? "Invalid request" }),
            _ => StatusCode(500, new ApiErrorMessageDto { message = result.Message ?? "Server error" })
        };
    }
}

