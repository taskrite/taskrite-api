using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportReplyReceiptTests
{
    [Fact]
    public async Task LostAckAndConcurrentReplayReturnOneReceiptAndRunSideEffectsOnce()
    {
        var fixture = new Fixture();
        var parallel = await Task.WhenAll(fixture.Send("intent", " Reply "), fixture.Send("intent", "Reply"));
        Assert.All(parallel, attempt => Assert.True(attempt.Succeeded));
        var replay = await fixture.Send("intent", "Reply");
        Assert.True(replay.Succeeded);
        Assert.All(parallel, attempt => Assert.Equal(replay.Value!.ResponseId, attempt.Value!.ResponseId));
        Assert.Equal(1, fixture.Replies);
        Assert.Equal(1, fixture.Events);
    }

    [Fact]
    public async Task SameKeyDifferentPayloadConflictsAndDistinctScopeOrIntentCanWrite()
    {
        var fixture = new Fixture();
        var first = await fixture.Send("intent", "first");
        var conflict = await fixture.Send("intent", "second");
        Assert.Equal(OperationErrorType.Conflict, conflict.ErrorType);
        Assert.Equal("support_reply_key_conflict", conflict.Code);
        var distinct = new[]
        {
            await fixture.Send("other", "first"),
            await fixture.Send("intent", "first", ticket: 40),
            await fixture.Send("intent", "first", product: 8),
            await fixture.Send("intent", "first", user: 9)
        };
        Assert.Equal(5, distinct.Append(first).Select(result => result.Value!.ResponseId).Distinct().Count());
    }

    [Fact]
    public async Task ReplayRevalidatesSessionProductTicketAndTransactionalVisibility()
    {
        var fixture = new Fixture();
        await fixture.Send("intent", "first");
        Assert.Equal(OperationErrorType.Unauthorized, (await fixture.Send("intent", "first", user: 0)).ErrorType);
        fixture.ProductAllowed = false;
        Assert.Equal(OperationErrorType.Forbidden, (await fixture.Send("intent", "first")).ErrorType);
        fixture.ProductAllowed = true;
        fixture.TicketAllowed = false;
        Assert.Equal(OperationErrorType.Forbidden, (await fixture.Send("intent", "first")).ErrorType);
        fixture.TicketAllowed = true;
        fixture.VisibleInTransaction = false;
        Assert.Equal(OperationErrorType.Forbidden, (await fixture.Send("intent", "first")).ErrorType);
        Assert.Equal(1, fixture.Replies);
        Assert.Equal(1, fixture.Events);
    }

    [Fact]
    public async Task LegacyRepliesIgnoreReceiptCapabilityAndUnknownOrInvalidWritesNeverDispatch()
    {
        var fixture = new Fixture { ReceiptSchemaAvailable = false, FailRealtime = true };
        Assert.Equal(OperationErrorType.ServiceUnavailable, (await fixture.Send("intent", "first")).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await fixture.Send("two,keys", "first")).ErrorType);
        Assert.Equal(OperationErrorType.Validation, (await fixture.Send("intent", "[[INTERNAL_NOTE]] note")).ErrorType);
        Assert.Equal(0, fixture.Events);
        Assert.True((await fixture.Send(null, "first")).Succeeded);
        Assert.True((await fixture.Send(null, "first")).Succeeded);
        Assert.Equal(2, fixture.Replies);
        Assert.Equal(2, fixture.Events);
    }

    [Fact]
    public async Task CancellationBeforeWritePropagatesWithoutSideEffects()
    {
        var fixture = new Fixture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Send("intent", "first", cancellationToken: new(true)));
        Assert.Equal((0, 0), (fixture.Replies, fixture.Events));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("intent")]
    public async Task RevocationAfterAdmissionReturnsForbiddenForBothReplyPaths(string? key)
    {
        var fixture = new Fixture { VisibleInTransaction = false };
        var result = await fixture.Send(key, "Reply");
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Equal((0, 0), (fixture.Replies, fixture.Events));
    }

    [Fact]
    public async Task RevocationAtDeleteMapsToForbiddenWithoutRealtimeSideEffects()
    {
        var fixture = new Fixture { VisibleInTransaction = false };
        var service = new SupportTicketResponseService(new User(7), fixture, fixture, fixture);
        var result = await service.DeleteAsync(3, 14, 21);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.Equal((0, 0), (fixture.Replies, fixture.Events));
    }

    private sealed record User(int UserId) : ICurrentUserService
    {
        public bool IsAuthenticated => UserId > 0;
    }

    private sealed class Fixture : IProductAccessService, ISupportTicketResponseRepository,
        ISupportTicketRealtimeNotifier
    {
        private readonly Dictionary<(int Product, int Ticket, int User, string Key), (int Id, string Content)> receipts = new();
        public bool ProductAllowed { get; set; } = true;
        public bool TicketAllowed { get; set; } = true;
        public bool VisibleInTransaction { get; set; } = true;
        public bool ReceiptSchemaAvailable { get; set; } = true;
        public bool FailRealtime { get; set; }
        public int Replies, Events;

        public Task<OperationResult<AddTicketResponseResult>> Send(
            string? key,
            string content,
            int product = 3,
            int ticket = 14,
            int user = 7,
            CancellationToken cancellationToken = default)
            => new SupportTicketResponseService(new User(user), this, this, this)
                .AddAsync(product, ticket, new() { Content = content, IdempotencyKey = key }, cancellationToken);

        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ProductAllowed);
        }

        public Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(TicketAllowed);

        public Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(new TicketActorContext());

        public Task<int> AddResponseAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, CancellationToken cancellationToken = default)
        {
            if (!VisibleInTransaction)
                throw new UnauthorizedAccessException("revoked after admission");
            return Task.FromResult(Interlocked.Increment(ref Replies));
        }

        public async Task<TicketReplyWrite> AddResponseWithReceiptAsync(int productId, int ticketId, int userId, string content,
            TicketActorContext actor, string key, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (!VisibleInTransaction)
                return new(TicketReplyWriteStatus.Forbidden);
            if (!ReceiptSchemaAvailable)
                throw new SupportTicketReceiptUnavailableException();
            lock (receipts)
            {
                var scope = (productId, ticketId, userId, key);
                if (receipts.TryGetValue(scope, out var stored))
                    return stored.Content == content ? new(TicketReplyWriteStatus.Replayed, stored.Id) : new(TicketReplyWriteStatus.Conflict);
                var id = Interlocked.Increment(ref Replies);
                receipts.Add(scope, (id, content));
                return new(TicketReplyWriteStatus.Created, id);
            }
        }

        public Task<string?> DeleteResponseAsync(int productId, int ticketId, int responseId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default)
            => throw (VisibleInTransaction ? new NotSupportedException() : new UnauthorizedAccessException("revoked after admission"));

        public Task TicketChangedAsync(int productId, int ticketId, string action, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Events);
            return FailRealtime ? Task.FromException(new InvalidOperationException("fixture")) : Task.CompletedTask;
        }
    }
}
