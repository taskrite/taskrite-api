using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public sealed class ProductsController : ControllerBase
{
    private readonly IProductService _productService;
    private readonly IProductInvitationService _invitationService;
    private readonly IProductRoleService _productRoleService;

    public ProductsController(IProductService productService, IProductInvitationService invitationService, IProductRoleService productRoleService)
    {
        _productService = productService;
        _invitationService = invitationService;
        _productRoleService = productRoleService;
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null, [FromQuery] string? status = null, CancellationToken cancellationToken = default, [FromQuery] bool legacyInlineLogos = false, [FromQuery] int? accountId = null)
    {
        var result = await _productService.GetProductsAsync(page, pageSize, search, status, cancellationToken, legacyInlineLogos, accountId);
        return ToProductResult(result);
    }

    [HttpPost("card-summaries")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> GetCardSummaries(
        [FromBody] ProductCardSummaryRequest request,
        [FromServices] ProductCardSummaryService summaries, CancellationToken cancellationToken)
        => this.ToActionResult(await summaries.ReadAsync(request, cancellationToken));

    [HttpGet("roles")]
    public async Task<IActionResult> GetRoles(CancellationToken cancellationToken)
    {
        var result = await _productRoleService.GetRolesAsync(cancellationToken);
        return ToProductResult(result);
    }

    [HttpGet("user/role/{productId:int}")]
    public async Task<IActionResult> GetUserRole(int productId, CancellationToken cancellationToken)
    {
        var result = await _productService.GetUserRoleAsync(productId, cancellationToken);
        return ToProductResult(result);
    }

    [HttpGet("{id:int}/team")]
    public async Task<IActionResult> GetTeam(int id, CancellationToken cancellationToken)
    {
        var result = await _productService.GetTeamAsync(id, cancellationToken);
        return ToProductResult(result);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] ProductUpdateDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _productService.UpdateAsync(id, dto, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to update product" });
        }
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _productService.DeleteAsync(id, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to delete product" });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ProductCreateDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _productService.CreateAsync(dto, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to create product" });
        }
    }

    [HttpGet("{id:int}/invitations")]
    public async Task<IActionResult> GetInvitations(int id, CancellationToken cancellationToken)
    {
        var result = await _invitationService.GetInvitationsAsync(id, cancellationToken);
        return ToProductResult(result);
    }

    [HttpPost("invitations")]
    public async Task<IActionResult> CreateInvitation([FromBody] InvitationCreateDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _invitationService.CreateInvitationAsync(dto, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to create invitation" });
        }
    }

    [AllowAnonymous]
    [HttpGet("invitations/lookup")]
    public async Task<IActionResult> LookupInvitation([FromQuery] string token, CancellationToken cancellationToken)
    {
        var result = await _invitationService.GetInvitationByTokenAsync(token, cancellationToken);
        return ToPublicInvitationResult(result);
    }

    [AllowAnonymous]
    [HttpPost("invitations/accept-by-token")]
    public async Task<IActionResult> AcceptInvitationByToken([FromBody] InvitationSignupDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _invitationService.AcceptInvitationByTokenAsync(dto, cancellationToken);
            return ToPublicInvitationResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to accept invitation" });
        }
    }

    [HttpGet("invitations/my")]
    public async Task<IActionResult> GetMyInvitations(CancellationToken cancellationToken)
    {
        var result = await _invitationService.GetMyInvitationsAsync(cancellationToken);
        return ToProductResult(result);
    }

    [HttpPut("invitations/{id:int}/accept")]
    public async Task<IActionResult> AcceptInvitation(int id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _invitationService.AcceptInvitationAsync(id, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to accept invitation" });
        }
    }

    [HttpPut("invitations/{id:int}/reject")]
    public async Task<IActionResult> RejectInvitation(int id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _invitationService.RejectInvitationAsync(id, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to reject invitation" });
        }
    }

    [HttpDelete("invitations/{id:int}")]
    public async Task<IActionResult> CancelInvitation(int id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _invitationService.CancelInvitationAsync(id, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Failed to cancel invitation" });
        }
    }

    [HttpGet("{id:int}/users")]
    public async Task<IActionResult> GetUsers(int id, CancellationToken cancellationToken)
    {
        var result = await _productService.GetUsersAsync(id, cancellationToken);
        return ToProductResult(result);
    }

    [HttpPut("{productId:int}/team/{userId:int}")]
    public async Task<IActionResult> SoftDeleteTeamMember(int productId, int userId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _productService.SoftDeleteTeamMemberAsync(productId, userId, cancellationToken);
            return ToProductResult(result);
        }
        catch
        {
            return StatusCode(500, new ErrorResponseDto { Message = "Server error" });
        }
    }

    private IActionResult ToProductResult<T>(OperationResult<T> result)
        => this.ToActionResult(result, unauthorizedMessage: "Invalid token", forbiddenMessage: "Forbidden", notFoundMessage: "Not found", serverErrorMessage: "Server error");

    /// <summary>For the endpoints an invited person can call before signing in.</summary>
    private IActionResult ToPublicInvitationResult<T>(OperationResult<T> result)
        => this.ToActionResult(result, unauthorizedMessage: "Unauthorized", forbiddenMessage: "Forbidden", notFoundMessage: "Invitation not found", serverErrorMessage: "Server error");
}
