using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Cdn;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
public sealed class PrivateAvatarController(IPrivateImageRepository repository, ICurrentUserService user, PrivateStorageRouter storage) : ControllerBase
{
    [HttpGet("/uploads/avatars/{fileName}")]
    public async Task<IActionResult> Get(string fileName, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.Vary = "Authorization, X-TaskRite-Account-Id";
        Response.Headers.XContentTypeOptions = "nosniff";
        if (!user.IsAuthenticated || user.UserId <= 0)
            return Unauthorized();
        if (!Regex.IsMatch(fileName, @"^user-[1-9][0-9]*-[a-f0-9]{32}\.(png|jpg|jpeg|gif|webp)$"))
            return NotFound();
        var publicPath = "/uploads/avatars/" + fileName;
        var image = await repository.AvatarAsync(publicPath, user.UserId, cancellationToken);
        if (image == null)
            return NotFound();
        if (PrivateObjectKey.IsReference(image.Reference))
        {
            var targetId = fileName.Split('-')[1];
            if (image.Reference != $"r2:v1/avatars/{fileName}" && !image.Reference.StartsWith($"r2:v1/avatars/migration/{targetId}/", StringComparison.Ordinal))
                return NotFound();
        }
        var stream = await storage.OpenReadAsync("avatars", image.Reference, cancellationToken);
        return stream == null ? NotFound() : File(stream, PrivateImageData.MimeForName(fileName));
    }
}
