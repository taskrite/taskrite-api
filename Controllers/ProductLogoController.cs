using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/products/{productId:int}/logo")]
public sealed class ProductLogoController(IPrivateImageRepository repository, ICurrentUserService user, ProductLogoStorage storage) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(int productId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.Vary = "Authorization, X-TaskRite-Account-Id";
        Response.Headers.XContentTypeOptions = "nosniff";
        if (!user.IsAuthenticated || user.UserId <= 0)
            return Unauthorized();
        var image = await repository.ProductLogoAsync(productId, user.UserId, cancellationToken);
        if (image == null)
            return NotFound();
        var value = image.Reference;
        try
        {
            var stream = await storage.OpenReadAsync(productId, value, cancellationToken);
            if (stream == null)
                return NotFound();
            var mime = value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? value["data:".Length..value.IndexOf(';')]
                : PrivateImageData.MimeForName(value);
            if (!mime.StartsWith("image/", StringComparison.Ordinal))
            {
                await stream.DisposeAsync();
                return NotFound();
            }
            return File(stream, mime);
        }
        catch (ArgumentException)
        {
            // The stored image is not one the API may serve.
            return NotFound();
        }
    }
}
