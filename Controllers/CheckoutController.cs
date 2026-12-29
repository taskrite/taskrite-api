using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/checkout")]
public sealed class CheckoutController : ControllerBase
{
    private readonly ICheckoutService _checkoutService;

    public CheckoutController(ICheckoutService checkoutService)
    {
        _checkoutService = checkoutService;
    }

    [HttpGet("cart")]
    public async Task<IActionResult> GetCart(CancellationToken cancellationToken)
    {
        var result = await _checkoutService.GetCartAsync(cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpPost("cart/items")]
    public async Task<IActionResult> AddCartItem([FromBody] AddCheckoutCartItemRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.AddCartItemAsync(request, cancellationToken);
        return this.ToActionResult(result, validationMessage: "Invalid cart item.");
    }

    [HttpPut("cart/items/{id:long}")]
    public async Task<IActionResult> UpdateCartItem(long id, [FromBody] UpdateCheckoutCartItemRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.UpdateCartItemAsync(id, request, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Cart item not found.", validationMessage: "Invalid cart item.");
    }

    [HttpDelete("cart/items/{id:long}")]
    public async Task<IActionResult> DeleteCartItem(long id, CancellationToken cancellationToken)
    {
        var result = await _checkoutService.DeleteCartItemAsync(id, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "Cart item not found.");
    }

    [HttpPost("quote")]
    public async Task<IActionResult> Quote(CancellationToken cancellationToken)
    {
        var result = await _checkoutService.QuoteAsync(cancellationToken);
        return this.ToActionResult(result, validationMessage: "Unable to calculate quote.");
    }

    [HttpPost("orders")]
    public async Task<IActionResult> CreateOrder([FromBody] CreateCheckoutOrderRequestDto request, CancellationToken cancellationToken)
    {
        var headerIdempotencyKey = Request.Headers.TryGetValue("Idempotency-Key", out var value) ? value.FirstOrDefault() : null;
        var result = await _checkoutService.CreateOrderAsync(request, headerIdempotencyKey, cancellationToken);
        return this.ToActionResult(result, validationMessage: "Unable to create order.", successStatusCode: StatusCodes.Status201Created);
    }
}
