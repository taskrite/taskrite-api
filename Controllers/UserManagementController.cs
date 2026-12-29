using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/user-management/users")]
public sealed class UserManagementController : ControllerBase
{
    private readonly IUserManagementService _userManagementService;

    public UserManagementController(IUserManagementService userManagementService)
    {
        _userManagementService = userManagementService;
    }

    [HttpGet("access")]
    public async Task<IActionResult> Access(CancellationToken cancellationToken)
    {
        var result = await _userManagementService.GetAccessAsync(cancellationToken);
        return Ok(new { canManageUsers = result.Succeeded && result.Value });
    }

    [HttpGet]
    public async Task<IActionResult> GetUsers(CancellationToken cancellationToken)
    {
        var result = await _userManagementService.GetUsersAsync(cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpPost]
    public async Task<IActionResult> CreateUser([FromBody] CreateUserManagementRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _userManagementService.CreateUserAsync(request, cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserManagementRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _userManagementService.UpdateUserAsync(id, request, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "User not found.");
    }

    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, CancellationToken cancellationToken)
    {
        var result = await _userManagementService.ResetPasswordAsync(id, cancellationToken);
        return this.ToActionResult(result, notFoundMessage: "User not found.");
    }
}

