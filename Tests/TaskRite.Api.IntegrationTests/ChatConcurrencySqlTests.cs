using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Conversations, votes and reactions stay correct when requests arrive together.</summary>
public sealed class ChatConcurrencySqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    private const int ParallelRequests = 8;

    [Fact]
    public async Task A_direct_conversation_never_reuses_a_group_of_the_same_two_members()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var chat = new ChatServiceTestHost(fixture).Create(data.UserAId, data.UserAUsername);
        try
        {
            var group = Value<CreateGroupResponseDto>(await chat.CreateGroup(new()
            {
                Name = "Pair",
                ProductId = data.ProductAId,
                UserIds = [data.UserBId, data.UserBId]
            }));
            Assert.Equal(
                2,
                await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatGroupMembers WHERE GroupId=@Id", new { group.Id }));

            var direct = Value<CreateGroupWithUsersDto>(await StartDirect(data, data.UserBUsername));
            var again = Value<CreateGroupWithUsersDto>(await StartDirect(data, data.UserBUsername));

            Assert.NotEqual(group.Id, direct.Id);
            Assert.Equal(direct.Id, again.Id);
            Assert.False(await sql.ExecuteScalarAsync<bool>("SELECT IsGroup FROM dbo.ChatGroups WHERE Id=@Id", new { direct.Id }));
        }
        finally
        {
            await DeleteChatsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task Parallel_requests_create_one_direct_conversation()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        try
        {
            var started = await Task.WhenAll(Enumerable.Range(0, ParallelRequests).Select(_ => StartDirect(data, data.UserBUsername)));

            Assert.Single(started.Select(result => Value<CreateGroupWithUsersDto>(result).Id).Distinct());
            Assert.Equal(1, await CountConversationsAsync(sql, data.ProductAId));
        }
        finally
        {
            await DeleteChatsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task A_refused_member_leaves_no_conversation_behind()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var chat = new ChatServiceTestHost(fixture).Create(data.UserAId, data.UserAUsername);
        try
        {
            Assert.IsNotType<OkObjectResult>(await StartDirect(data, data.OutsiderUsername));
            Assert.IsNotType<OkObjectResult>(await chat.CreateGroup(new()
            {
                Name = "Refused",
                ProductId = data.ProductAId,
                UserIds = [data.UserBId, data.OutsiderUserId]
            }));
            Assert.Equal(0, await CountConversationsAsync(sql, data.ProductAId));
        }
        finally
        {
            await DeleteChatsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task Parallel_votes_of_one_user_count_once_and_an_expired_poll_takes_none()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var polls = new ChatPollRepository(fixture.Configuration);
        try
        {
            var conversation = await InsertConversationAsync(sql, data);
            var open = await polls.CreatePollAsync(conversation, data.UserAId, "Open?", ["Yes", "No"], TurkeyTime.Now.AddHours(1));
            var votes = await Task.WhenAll(Enumerable.Range(0, ParallelRequests)
                .Select(index => polls.AddVoteAsync(open.Id, open.Options[index % 2].Id, data.UserBId)));

            Assert.Single(votes, vote => vote.Success);
            Assert.All(votes.Where(vote => !vote.Success), vote => Assert.Equal(ChatPollVoteErrors.DuplicateVote, vote.Error));
            Assert.Equal(1, await CountVotesAsync(sql, open.Id));

            var expired = await polls.CreatePollAsync(conversation, data.UserAId, "Expired?", ["Yes", "No"], TurkeyTime.Now.AddMinutes(-1));
            Assert.Equal(ChatPollVoteErrors.PollExpired, (await polls.AddVoteAsync(expired.Id, expired.Options[0].Id, data.UserBId)).Error);
            Assert.Equal(0, await CountVotesAsync(sql, expired.Id));

            var endless = await polls.CreatePollAsync(conversation, data.UserAId, "No end?", ["Yes", "No"]);
            Assert.Equal(
                ChatPollVoteErrors.OptionDoesNotBelongToPoll,
                (await polls.AddVoteAsync(endless.Id, open.Options[0].Id, data.UserBId)).Error);
            Assert.True((await polls.AddVoteAsync(endless.Id, endless.Options[0].Id, data.UserBId)).Success);
            Assert.NotNull(await polls.RemoveVoteAsync(endless.Id, data.UserBId));
        }
        finally
        {
            await DeleteChatsAsync(sql, data.ProductAId);
        }
    }

    [Fact]
    public async Task Parallel_reactions_never_store_the_same_one_twice()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var reactions = new ChatReactionRepository(fixture.Configuration);
        const string Thumb = "\U0001F44D", Party = "\U0001F389";
        try
        {
            var conversation = await InsertConversationAsync(sql, data);
            var message = await sql.ExecuteScalarAsync<int>(
                """
                INSERT dbo.ChatMessages(GroupId,UserId,Message)
                VALUES(@conversation,@user,'Synthetic');
                SELECT CAST(SCOPE_IDENTITY() AS int)
                """,
                new { conversation, user = data.UserAId });
            Task<int> Count()
                => sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessageReactions WHERE MessageId=@message", new { message });
            Task<ChatReactionToggleResult> Toggle(string emoji) => reactions.ToggleReactionAsync(message, data.UserBId, emoji);

            // An odd number of toggles that run one after the other ends with exactly one reaction.
            var toggles = await Task.WhenAll(Enumerable.Range(0, ParallelRequests + 1).Select(_ => Toggle(Thumb)));
            Assert.Equal(ParallelRequests / 2 + 1, toggles.Count(toggle => toggle.WasAdded));
            Assert.All(toggles, toggle => Assert.Equal(conversation, toggle.GroupId));
            Assert.Equal(1, await Count());

            // Another emoji is another reaction, whatever the collation of the column says.
            Assert.True((await Toggle(Party)).WasAdded);
            Assert.Equal(2, await Count());

            Assert.False((await Toggle(Thumb)).WasAdded);
            Assert.Equal(1, await Count());
        }
        finally
        {
            await DeleteChatsAsync(sql, data.ProductAId);
        }
    }

    private Task<IActionResult> StartDirect(MobileTaskManagementFixture data, string otherUsername)
        => new ChatServiceTestHost(fixture).Create(data.UserAId, data.UserAUsername)
            .CreateDirectGroup(new() { ProductId = data.ProductAId, Usernames = [data.UserAUsername, otherUsername] });

    private static T Value<T>(IActionResult result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result).Value);

    private static Task<int> CountConversationsAsync(SqlConnection sql, int product)
        => sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatGroups WHERE ProductId=@product", new { product });

    private static Task<int> CountVotesAsync(SqlConnection sql, int poll)
        => sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatPollVotes WHERE PollId=@poll", new { poll });

    private static Task<int> InsertConversationAsync(SqlConnection sql, MobileTaskManagementFixture data)
        => sql.ExecuteScalarAsync<int>(
            """
            INSERT dbo.ChatGroups(Name,ProductId,CreatedBy)
            VALUES('Synthetic',@product,@user);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """,
            new { product = data.ProductAId, user = data.UserAId });

    private static Task DeleteChatsAsync(SqlConnection sql, int product) => sql.ExecuteAsync("""
        DECLARE @groups TABLE(Id int); INSERT @groups SELECT Id FROM dbo.ChatGroups WHERE ProductId=@product;
        DELETE v FROM dbo.ChatPollVotes v JOIN dbo.ChatPolls p ON p.Id=v.PollId WHERE p.GroupId IN (SELECT Id FROM @groups);
        DELETE o FROM dbo.ChatPollOptions o JOIN dbo.ChatPolls p ON p.Id=o.PollId WHERE p.GroupId IN (SELECT Id FROM @groups);
        DELETE dbo.ChatPolls WHERE GroupId IN (SELECT Id FROM @groups);
        DELETE r FROM dbo.ChatMessageReactions r JOIN dbo.ChatMessages m ON m.Id=r.MessageId WHERE m.GroupId IN (SELECT Id FROM @groups);
        DELETE dbo.ChatMessages WHERE GroupId IN (SELECT Id FROM @groups);
        DELETE dbo.ChatGroupMembers WHERE GroupId IN (SELECT Id FROM @groups);
        DELETE dbo.ChatGroups WHERE Id IN (SELECT Id FROM @groups);
        """, new { product });
}
