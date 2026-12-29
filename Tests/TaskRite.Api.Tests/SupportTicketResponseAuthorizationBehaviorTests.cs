using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>
/// BE-004: executes SupportTicketResponseService instead of searching its source text. A denied product or
/// ticket check must stop the call before any write or side effect. The source-order test in
/// CrossTenantObjectIsolationTests stays as a quick guard; this asserts the behaviour.
/// </summary>
public sealed class SupportTicketResponseAuthorizationBehaviorTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Denied_product_or_ticket_access_produces_no_write_and_no_side_effects(bool productAccess, bool ticketAccess)
    {
        var repository = new RecordingRepository { TicketAccess = ticketAccess };
        var realtime = new RecordingRealtime();
        var service = new SupportTicketResponseService(new User(), new ProductAccess(productAccess), repository, realtime);

        var result = await service.AddAsync(7, 42, new AddTicketResponseRequest { Content = "Synthetic reply" });

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Equal(0, repository.Writes);
        Assert.Equal(0, realtime.Changes);
    }

    [Fact]
    public async Task Allowed_reply_is_written_once_and_then_announced()
    {
        var repository = new RecordingRepository { TicketAccess = true };
        var realtime = new RecordingRealtime();
        var service = new SupportTicketResponseService(new User(), new ProductAccess(true), repository, realtime);

        var result = await service.AddAsync(7, 42, new AddTicketResponseRequest { Content = "Synthetic reply" });

        Assert.True(result.Succeeded);
        Assert.Equal(1, repository.Writes);
        Assert.Equal(1, realtime.Changes);
    }

    private sealed class User : ICurrentUserService
    {
        public int UserId => 11;
        public bool IsAuthenticated => true;
    }

    private sealed class ProductAccess(bool allowed) : IProductAccessService
    {
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(allowed);
    }

    private sealed class RecordingRepository : ISupportTicketResponseRepository
    {
        public bool TicketAccess { get; init; }
        public int Writes { get; private set; }
        public Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(TicketAccess);
        public Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(new TicketActorContext());

        public Task<int> AddResponseAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Task.FromResult(501);
        }

        public Task<TicketReplyWrite> AddResponseWithReceiptAsync(
            int productId,
            int ticketId,
            int userId,
            string content,
            TicketActorContext actor,
            string key,
            CancellationToken cancellationToken = default)
        {
            Writes++;
            return Task.FromResult(new TicketReplyWrite(TicketReplyWriteStatus.Created, 501));
        }

        public Task<string?> DeleteResponseAsync(int productId, int ticketId, int responseId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Task.FromResult<string?>(null);
        }
    }

    private sealed class RecordingRealtime : ISupportTicketRealtimeNotifier
    {
        public int Changes { get; private set; }

        public Task TicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken = default)
        {
            Changes++;
            return Task.CompletedTask;
        }
    }
}
