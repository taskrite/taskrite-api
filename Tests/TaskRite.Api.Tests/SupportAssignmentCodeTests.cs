using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportAssignmentCodeTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task IneligibleAssigneeHasOnePublicCodeWithoutWriting(bool inProduct, bool inDepartment)
    {
        var repository = new Repository { InProduct = inProduct, InDepartment = inDepartment };
        var service = new SupportTicketUpdateService(new User(), new Access(true), repository, null!, null!);
        var result = await service.UpdateAsync(1, 2, new UpdateSupportTicketRequest { AssignedTo = 9 });
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.Equal("support_assignee_unavailable", result.Code);
        Assert.False(repository.Written);
        var controller = new SupportTicketsController(null!, null!, null!, null!, service, null!, null!, null!, null!, null!, null!);
        var wire = Assert.IsType<BadRequestObjectResult>(await controller.UpdateTicket(1, 2, new UpdateTicketDto { AssignedTo = 9 }));
        var json = JsonDocument.Parse(JsonSerializer.Serialize(wire.Value)).RootElement;
        Assert.Equal("support_assignee_unavailable", json.GetProperty("code").GetString());
        Assert.True(json.TryGetProperty("error", out _));
    }

    [Theory]
    [InlineData(false, false, OperationErrorType.Forbidden)]
    [InlineData(true, true, OperationErrorType.NotFound)]
    public async Task DenialAndMissingTicketHaveNoBusinessCode(bool allowed, bool missing, OperationErrorType type)
    {
        var repository = new Repository { Missing = missing };
        var service = new SupportTicketUpdateService(new User(), new Access(allowed), repository, null!, null!);
        var result = await service.UpdateAsync(1, 2, new UpdateSupportTicketRequest { AssignedTo = 9 });
        Assert.Equal(type, result.ErrorType);
        Assert.Null(result.Code);
        Assert.False(repository.Written);
    }

    private sealed class User : ICurrentUserService
    {
        public int UserId => 1;
        public bool IsAuthenticated => true;
    }

    private sealed class Access(bool allowed) : IProductAccessService
    {
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(allowed);
    }

    private sealed class Repository : ISupportTicketUpdateRepository
    {
        public bool InProduct = true, InDepartment = true, Missing, Written;
        public Task<bool> CanAccessTicketAsync(int p, int t, int u, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanAssignTicketAsync(int p, int u, CancellationToken ct = default) => Task.FromResult(true);

        public Task<SupportTicketUpdateState?> GetStateAsync(int p, int t, CancellationToken ct = default)
            => Task.FromResult(Missing ? null : new SupportTicketUpdateState { OldAssigned = null, ToDepartmentId = 3 });

        public Task<bool> IsUserInProductAsync(int p, int u, CancellationToken ct = default) => Task.FromResult(InProduct);
        public Task<bool> IsUserInDepartmentForProductAsync(int p, int u, int d, CancellationToken ct = default) => Task.FromResult(InDepartment);

        public Task<TicketActorContext> GetActorContextAsync(int p, int u, CancellationToken ct = default)
            => throw new InvalidOperationException("Must not load actor after validation failure");

        public Task<SupportTicketUpdateResult?> UpdateAsync(
            int p,
            int t,
            int u,
            UpdateSupportTicketRequest request,
            SupportTicketUpdateState state,
            TicketActorContext actor,
            CancellationToken ct = default)
        {
            Written = true;
            throw new InvalidOperationException("Must not write");
        }
    }
}
