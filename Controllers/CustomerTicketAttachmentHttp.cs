using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.CustomerTicketing.Attachments;

namespace TaskRite.Api.Controllers;

/// <summary>Reads and sends ticket files over HTTP, the same way for the operations desk and the customer portal.</summary>
internal static class CustomerTicketAttachmentHttp
{
    // Plan limits apply in the service; this only bounds the raw HTTP body (50 MB file + multipart overhead).
    public const long RequestLimit = 53_477_376;

    /// <summary>First bytes of the file that show whether its content matches its type.</summary>
    private const int SignatureLength = 16;

    public static async Task<CustomerTicketAttachmentUpload> ToUploadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        var headerBytes = new byte[Math.Min(SignatureLength, file.Length)];
        await using (var content = file.OpenReadStream())
        {
            await content.ReadAtLeastAsync(headerBytes, headerBytes.Length, throwOnEndOfStream: false, cancellationToken);
        }

        return new CustomerTicketAttachmentUpload
        {
            OriginalName = file.FileName,
            MimeType = file.ContentType ?? "",
            FileSize = file.Length,
            HeaderBytes = headerBytes,
            WriteToStreamAsync = (stream, token) => file.CopyToAsync(stream, token)
        };
    }

    public static IActionResult File(ControllerBase controller, CustomerTicketAttachmentDownload download)
    {
        var asciiName = Regex.Replace(download.Name, @"[^\x20-\x7E]", "_").Replace("\"", "_");
        var encodedName = Uri.EscapeDataString(download.Name);
        var headers = controller.Response.Headers;
        // Always a download: never let a shared file render (and run) in the application's origin.
        headers["Content-Disposition"] = $"attachment; filename=\"{asciiName}\"; filename*=UTF-8''{encodedName}";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Cache-Control"] = "private, no-store";
        headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        return controller.File(download.Content, download.MimeType);
    }
}
