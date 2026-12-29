using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Tests.TenantRemediation;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatPollServiceTests
{
    private static readonly ChatCaller Caller = new(7, "voter");

    [Theory]
    [InlineData(ChatPollVoteErrors.PollExpired, "The poll has expired.")]
    [InlineData(ChatPollVoteErrors.DuplicateVote, "You have already voted in this poll. Remove your previous vote first.")]
    [InlineData(ChatPollVoteErrors.OptionDoesNotBelongToPoll, "Invalid poll option.")]
    public async Task A_refused_vote_says_why_and_is_not_published(string error, string message)
    {
        var polls = Proxy.Create<IChatPollRepository>((method, _) => method.Name switch
        {
            "GetPollGroupIdAsync" => Task.FromResult<int?>(3),
            "AddVoteAsync" => Task.FromResult(new ChatPollVoteResult(1, 3, 5, 0, 0, false, error)),
            _ => throw new InvalidOperationException(method.Name)
        });
        var hub = new CapturingHub();

        var result = await new ChatPollService(hub, Access(), polls).VoteAsync(Caller, new() { PollId = 1, OptionId = 5 });

        Assert.Equal(message, result.Error?.Message);
        Assert.Empty(hub.Method);
    }

    [Fact]
    public async Task The_end_of_a_poll_is_stored_as_Turkey_time_like_the_clock_it_is_compared_with()
    {
        DateTime? stored = null;
        var polls = Proxy.Create<IChatPollRepository>((_, args) =>
        {
            stored = (DateTime?)args![4];
            return Task.FromResult(new ChatPollProjection(1, 3, "Q", 7, "voter", default, stored, [], 0));
        });

        await new ChatPollService(new CapturingHub(), Access(), polls).CreateAsync(Caller,
            new() { GroupId = 3, Question = "Q", Options = ["a", "b"], ExpiresAt = new DateTime(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc) });

        Assert.Equal(new DateTime(2026, 11, 4, 12, 0, 0), stored);
        Assert.Equal(DateTimeKind.Unspecified, stored!.Value.Kind);
    }

    private static IWorkItemAccessService Access()
        => Proxy.Create<IWorkItemAccessService>((_, _) => Task.FromResult(true));
}
