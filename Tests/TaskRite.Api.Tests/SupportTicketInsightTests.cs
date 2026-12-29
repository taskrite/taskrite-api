using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportTicketInsightTests
{
    [Fact]
    public async Task Insights_require_product_and_ticket_read_access()
    {
        var repository = new FakeRepository { TicketReadable = false };
        var service = new SupportTicketInsightService(new User(7), new Access(true), repository);
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetRequesterHistoryAsync(3, 14)).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetFollowersAsync(3, 14)).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await service.SetFollowingAsync(3, 14, true)).ErrorType);
        Assert.Empty(repository.Writes);

        var noProduct = new SupportTicketInsightService(new User(7), new Access(false), new FakeRepository());
        Assert.Equal(OperationErrorType.Forbidden, (await noProduct.GetFollowersAsync(3, 14)).ErrorType);
        var anonymous = new SupportTicketInsightService(new User(0), new Access(true), new FakeRepository());
        Assert.Equal(OperationErrorType.Unauthorized, (await anonymous.GetFollowersAsync(3, 14)).ErrorType);
    }

    [Fact]
    public async Task Following_only_ever_writes_the_signed_in_user()
    {
        var repository = new FakeRepository();
        var service = new SupportTicketInsightService(new User(7), new Access(true), repository);
        var followed = await service.SetFollowingAsync(3, 14, true);
        Assert.True(followed.Succeeded);
        Assert.True(followed.Value!.IsFollowing);
        var unfollowed = await service.SetFollowingAsync(3, 14, false);
        Assert.False(unfollowed.Value!.IsFollowing);
        Assert.Equal(new[] { (3, 14, 7, true), (3, 14, 7, false) }, repository.Writes);
    }

    [Fact]
    public async Task Missing_followers_schema_degrades_instead_of_failing()
    {
        var repository = new FakeRepository { SchemaAvailable = false };
        var service = new SupportTicketInsightService(new User(7), new Access(true), repository);
        var read = await service.GetFollowersAsync(3, 14);
        Assert.True(read.Succeeded);
        Assert.False(read.Value!.Available);
        Assert.Equal(OperationErrorType.ServiceUnavailable, (await service.SetFollowingAsync(3, 14, true)).ErrorType);
    }

    [Fact]
    public void Queries_apply_the_ticket_read_rule_for_the_person_receiving_data()
    {
        // Requester history: every ticket is filtered for the viewer (@UserId), including the anchor ticket.
        var history = SupportTicketInsightRepository.RequesterHistorySql;
        Assert.Equal(1, CountOf(SupportTicketInsightRepository.RequesterSql, InteractiveTicketAuthorization.VisiblePredicate));
        Assert.Equal(2, CountOf(history, InteractiveTicketAuthorization.VisiblePredicate));
        Assert.Contains("st.ID <> @TicketId", history);
        // Followers and notification recipients: filtered for each follower, never for the caller.
        foreach (var sql in new[] { SupportTicketInsightRepository.FollowersSql, SupportTicketFollowerNotifier.NotifyRecipientsSql })
        {
            Assert.Contains(SupportTicketInsightRepository.FollowerVisible, sql);
            Assert.DoesNotContain("@UserId", sql);
        }
        Assert.Contains("f.User_ID <> @ActorId", SupportTicketFollowerNotifier.NotifyRecipientsSql);
        Assert.Contains("f.User_ID <> st.Created_By", SupportTicketFollowerNotifier.NotifyRecipientsSql);
    }

    [Theory]
    [InlineData("resolved", "Resolved")]
    [InlineData("in-progress", "In progress")]
    [InlineData(null, "-")]
    public void Status_change_notifications_use_readable_labels(string? status, string expected)
        => Assert.Equal(expected, SupportTicketUpdateService.StatusLabel(status));

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private sealed record User(int UserId) : ICurrentUserService
    {
        public bool IsAuthenticated => UserId > 0;
    }

    private sealed class Access(bool allowed) : IProductAccessService
    {
        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(allowed);
    }

    private sealed class FakeRepository : ISupportTicketInsightRepository
    {
        public bool TicketReadable { get; init; } = true;
        public bool SchemaAvailable { get; init; } = true;
        public List<(int Product, int Ticket, int User, bool Following)> Writes { get; } = new();
        private readonly HashSet<int> followers = new();

        public Task<bool> CanReadTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(TicketReadable);

        public Task<RequesterHistory?> GetRequesterHistoryAsync(int productId, int ticketId, int viewerId, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<RequesterHistory?>(new RequesterHistory { RequesterId = 5 });

        public Task<IReadOnlyList<TicketFollower>?> GetFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TicketFollower>?>(SchemaAvailable ? followers.Select(id => new TicketFollower { UserId = id, Name = $"User {id}" }).ToList() : null);

        public Task<bool> SetFollowingAsync(int productId, int ticketId, int userId, bool following, CancellationToken cancellationToken = default)
        {
            if (!SchemaAvailable)
                return Task.FromResult(false);
            Writes.Add((productId, ticketId, userId, following));
            if (following)
                followers.Add(userId);
            else
                followers.Remove(userId);
            return Task.FromResult(true);
        }
    }
}
