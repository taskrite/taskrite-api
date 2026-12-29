using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.ProductColumns.Models;

namespace TaskRite.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class ProductColumnsController : ControllerBase
{
    private readonly IProductColumnService _productColumnService;

    public ProductColumnsController(IProductColumnService productColumnService)
    {
        _productColumnService = productColumnService;
    }

    // GET: api/productcolumns?productId=1
    [HttpGet]
    public async Task<IActionResult> GetProductColumns([FromQuery] int productId, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.ListAsync(productId, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not load columns");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not load columns"
            });
        }
    }

    // GET: api/productcolumns/5
    [HttpGet("{id}")]
    public async Task<IActionResult> GetProductColumn(int id, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.GetAsync(id, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not load the column");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not load the column"
            });
        }
    }

    // POST: api/productcolumns
    [HttpPost]
    public async Task<IActionResult> CreateProductColumn([FromBody] CreateProductColumnRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.CreateAsync(request, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not create the column", successStatusCode: StatusCodes.Status201Created);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not create the column"
            });
        }
    }

    // PUT: api/productcolumns/5
    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateProductColumn(int id, [FromBody] UpdateProductColumnRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.UpdateAsync(id, request, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not update the column");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not update the column"
            });
        }
    }

    // DELETE: api/productcolumns/5
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteProductColumn(
        int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteProductColumnRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.DeleteAsync(id, request, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not delete the column");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not delete the column"
            });
        }
    }

    // POST: api/productcolumns/reorder
    [HttpPost("reorder")]
    public async Task<IActionResult> ReorderColumns([FromBody] ReorderColumnsRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _productColumnService.ReorderAsync(request, cancellationToken);
            return this.ToActionResult(result, forbidWithoutBody: true, notFoundWithoutBody: true, serverErrorMessage: "Could not reorder columns");
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto
            {
                Message = "Could not reorder columns"
            });
        }
    }
}

