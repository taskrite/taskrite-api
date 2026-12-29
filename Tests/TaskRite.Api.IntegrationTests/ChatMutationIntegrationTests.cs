using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Chat.Models;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class ChatMutationIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _fixture;

    public ChatMutationIntegrationTests(SqlServerIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task Mention_preserves_explicit_recipient_and_permanent_product_navigation()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        var result = await service.SendMessage(new SendMessageDto
        {
            GroupId = tenant.GroupAId,
            Message = $"@{tenant.MemberAUsername} review"
        });
        Assert.IsType<OkObjectResult>(result);
        var message = Assert.Single(host.Notifications.Messages);
        Assert.Equal(0, message.ProductId);
        Assert.Equal(new[] { tenant.MemberAUserId }, message.UserIds);
        Assert.Contains($"productId={tenant.ProductAId}", message.ActionUrl);
        Assert.Contains($"groupId={tenant.GroupAId}", message.ActionUrl);
        Assert.Contains("messageId=", message.ActionUrl);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task SendMessage_ForeignGroup_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        var message = $"{tenant.RunKey}-foreign-send";

        var result = await service.SendMessage(new SendMessageDto { GroupId = tenant.GroupBId, Message = message });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountMessagesAsync(tenant.GroupBId, message));
        Assert.Equal(0, host.Hub.SendCount);
        Assert.Equal(0, host.Notifications.DispatchCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task SendMessage_SameProductNonMember_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ViewerAUserId, tenant.ViewerAUsername);
        var message = $"{tenant.RunKey}-non-member-send";

        var result = await service.SendMessage(new SendMessageDto { GroupId = tenant.GroupAId, Message = message });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountMessagesAsync(tenant.GroupAId, message));
        Assert.Equal(0, host.Hub.SendCount);
        Assert.Equal(0, host.Notifications.DispatchCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task PinConversation_ForeignGroup_IsDeniedWithoutPinWrite()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.PinConversation(tenant.GroupBId, new PinConversationRequestDto { ProductId = tenant.ProductBId });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountPinsAsync(tenant.ManagerAUserId, tenant.GroupBId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AddMember_ForeignProductUser_IsDeniedWithoutMembershipWrite()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.AddMember(new AddMemberDto { GroupId = tenant.GroupAId, UserId = tenant.OutsiderBUserId });

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, await tenant.CountGroupMembersAsync(tenant.GroupAId, tenant.OutsiderBUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AddMember_CallerWithBothProducts_CannotInjectForeignProductUser()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        await tenant.AddProductMembershipAsync(tenant.ProductBId, tenant.ManagerAUserId, roleId: 1);

        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.AddMember(new AddMemberDto { GroupId = tenant.GroupAId, UserId = tenant.OutsiderBUserId });

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, await tenant.CountGroupMembersAsync(tenant.GroupAId, tenant.OutsiderBUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task GetGroupMembers_ForeignGroup_IsDeniedWithoutReadReceiptWrite()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.GetGroupMembers(tenant.GroupBId);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountMessageReadsAsync(tenant.MessageBId, tenant.ManagerAUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ToggleReaction_ForeignMessage_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        const string emoji = "👍";

        var result = await service.ToggleReaction(new ToggleReactionDto { MessageId = tenant.MessageBId, Emoji = emoji });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountReactionsAsync(tenant.MessageBId, tenant.ManagerAUserId, emoji));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ToggleReaction_SameProductNonMember_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ViewerAUserId, tenant.ViewerAUsername);
        const string emoji = "🔥";

        var result = await service.ToggleReaction(new ToggleReactionDto { MessageId = tenant.MessageAId, Emoji = emoji });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountReactionsAsync(tenant.MessageAId, tenant.ViewerAUserId, emoji));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ToggleReaction_AccessibleMessage_WritesReactionAndBroadcasts()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        const string emoji = "✅";

        var result = await service.ToggleReaction(new ToggleReactionDto { MessageId = tenant.MessageAId, Emoji = emoji });

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(ok.Value);
        Assert.Equal(1, await tenant.CountReactionsAsync(tenant.MessageAId, tenant.ManagerAUserId, emoji));
        Assert.Equal(1, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task CreatePoll_AccessibleGroup_PersistsPollOptionsAndBroadcastsContractEvent()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        var question = $"{tenant.RunKey}-poll-create";

        var result = await service.CreatePoll(new CreatePollDto
        {
            GroupId = tenant.GroupAId,
            Question = question,
            Options = new List<string> { "Yes", "No" }
        });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, await tenant.CountPollsAsync(tenant.GroupAId, question));
        Assert.Equal(2, await tenant.CountPollOptionsForQuestionAsync(tenant.GroupAId, question));
        Assert.Equal(1, host.Hub.SendCount);
        Assert.Equal("PollCreated", Assert.Single(host.Hub.Clients.Proxy.Methods));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task CreatePoll_ForeignGroup_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);
        var question = $"{tenant.RunKey}-foreign-poll-create";

        var result = await service.CreatePoll(new CreatePollDto
        {
            GroupId = tenant.GroupBId,
            Question = question,
            Options = new List<string> { "Yes", "No" }
        });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountPollsAsync(tenant.GroupBId, question));
        Assert.Equal(0, await tenant.CountPollOptionsForQuestionAsync(tenant.GroupBId, question));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task VotePoll_AccessiblePoll_PersistsVoteAndBroadcastsContractEvent()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var poll = await tenant.AddPollAsync(tenant.GroupAId, tenant.ManagerAUserId, "poll-vote");
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.VotePoll(new VotePollDto { PollId = poll.PollId, OptionId = poll.OptionAId });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, await tenant.CountPollVotesAsync(poll.PollId, tenant.ManagerAUserId));
        Assert.Equal(1, await tenant.CountPollVotesForOptionAsync(poll.PollId, poll.OptionAId));
        Assert.Equal(1, host.Hub.SendCount);
        Assert.Equal("PollVoted", Assert.Single(host.Hub.Clients.Proxy.Methods));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task VotePoll_ForeignGroupPoll_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var poll = await tenant.AddPollAsync(tenant.GroupBId, tenant.OutsiderBUserId, "foreign-poll-vote");
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.VotePoll(new VotePollDto { PollId = poll.PollId, OptionId = poll.OptionAId });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountPollVotesAsync(poll.PollId, tenant.ManagerAUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task VotePoll_SameProductNonMember_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var poll = await tenant.AddPollAsync(tenant.GroupAId, tenant.ManagerAUserId, "non-member-poll-vote");
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ViewerAUserId, tenant.ViewerAUsername);

        var result = await service.VotePoll(new VotePollDto { PollId = poll.PollId, OptionId = poll.OptionAId });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(0, await tenant.CountPollVotesAsync(poll.PollId, tenant.ViewerAUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task VotePoll_CrossPollOptionInjection_IsDeniedWithoutDbWriteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var pollA = await tenant.AddPollAsync(tenant.GroupAId, tenant.ManagerAUserId, "poll-a");
        var pollB = await tenant.AddPollAsync(tenant.GroupAId, tenant.ManagerAUserId, "poll-b");
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.VotePoll(new VotePollDto { PollId = pollA.PollId, OptionId = pollB.OptionAId });

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, await tenant.CountPollVotesAsync(pollA.PollId, tenant.ManagerAUserId));
        Assert.Equal(0, await tenant.CountPollVotesForOptionAsync(pollA.PollId, pollB.OptionAId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task RemovePollVote_AccessiblePoll_RemovesVoteAndBroadcastsContractEvent()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var poll = await tenant.AddPollAsync(tenant.GroupAId, tenant.ManagerAUserId, "poll-remove");
        await tenant.AddPollVoteAsync(poll.PollId, poll.OptionAId, tenant.ManagerAUserId);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.RemovePollVote(new RemovePollVoteDto { PollId = poll.PollId });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(0, await tenant.CountPollVotesAsync(poll.PollId, tenant.ManagerAUserId));
        Assert.Equal(1, host.Hub.SendCount);
        Assert.Equal("PollVoteRemoved", Assert.Single(host.Hub.Clients.Proxy.Methods));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task RemovePollVote_ForeignGroupPoll_IsDeniedWithoutDbDeleteOrRealtime()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var poll = await tenant.AddPollAsync(tenant.GroupBId, tenant.OutsiderBUserId, "foreign-poll-remove");
        await tenant.AddPollVoteAsync(poll.PollId, poll.OptionAId, tenant.OutsiderBUserId);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.RemovePollVote(new RemovePollVoteDto { PollId = poll.PollId });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(1, await tenant.CountPollVotesAsync(poll.PollId, tenant.OutsiderBUserId));
        Assert.Equal(0, host.Hub.SendCount);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task GetGroups_ReturnsAccessibleGroupWithoutForeignGroupMetadata()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.GetGroups(tenant.ProductAId);

        var ok = Assert.IsType<OkObjectResult>(result);
        var groups = Assert.IsAssignableFrom<IReadOnlyCollection<GroupListItemDto>>(ok.Value);
        Assert.Contains(groups, group => group.id == tenant.GroupAId);
        Assert.DoesNotContain(groups, group => group.id == tenant.GroupBId);
        Assert.DoesNotContain(groups, group => string.Equals(group.name, $"{tenant.RunKey}-group-b", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task GetPinnedConversations_ReturnsOnlyAccessiblePins()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var groupA2Id = await tenant.AddAccessibleGroupAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.MemberAUserId, "group-a2");
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupAId, 1);
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, groupA2Id, 2);
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupBId, 3);

        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.GetPinnedConversations(tenant.ProductAId);

        var ok = Assert.IsType<OkObjectResult>(result);
        var groups = Assert.IsAssignableFrom<IReadOnlyCollection<GroupListItemDto>>(ok.Value);
        Assert.Contains(groups, group => group.id == tenant.GroupAId);
        Assert.Contains(groups, group => group.id == groupA2Id);
        Assert.DoesNotContain(groups, group => group.id == tenant.GroupBId);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task UpdatePinnedConversationOrder_ReordersCurrentUsersPins()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var groupA2Id = await tenant.AddAccessibleGroupAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.MemberAUserId, "group-a2");
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupAId, 1);
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, groupA2Id, 2);

        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.UpdatePinnedConversationOrder(new UpdatePinnedConversationOrderDto
        {
            ProductId = tenant.ProductAId,
            Items = new List<UpdatePinnedConversationOrderItemDto>
            {
                new() { ConversationId = groupA2Id, SortOrder = 1 },
                new() { ConversationId = tenant.GroupAId, SortOrder = 2 }
            }
        });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(1, await tenant.GetActivePinSortOrderAsync(tenant.ProductAId, tenant.ManagerAUserId, groupA2Id));
        Assert.Equal(2, await tenant.GetActivePinSortOrderAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupAId));
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task UpdatePinnedConversationOrder_ForeignGroupInjection_IsDeniedWithoutChangingExistingOrder()
    {
        await using var tenant = await TenantIsolationSqlFixture.CreateAsync(_fixture);
        var groupA2Id = await tenant.AddAccessibleGroupAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.MemberAUserId, "group-a2");
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupAId, 1);
        await tenant.AddPinAsync(tenant.ProductAId, tenant.ManagerAUserId, groupA2Id, 2);

        var host = new ChatServiceTestHost(_fixture);
        var service = host.Create(tenant.ManagerAUserId, tenant.ManagerAUsername);

        var result = await service.UpdatePinnedConversationOrder(new UpdatePinnedConversationOrderDto
        {
            ProductId = tenant.ProductAId,
            Items = new List<UpdatePinnedConversationOrderItemDto>
            {
                new() { ConversationId = groupA2Id, SortOrder = 1 },
                new() { ConversationId = tenant.GroupBId, SortOrder = 2 },
                new() { ConversationId = tenant.GroupAId, SortOrder = 3 }
            }
        });

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(1, await tenant.GetActivePinSortOrderAsync(tenant.ProductAId, tenant.ManagerAUserId, tenant.GroupAId));
        Assert.Equal(2, await tenant.GetActivePinSortOrderAsync(tenant.ProductAId, tenant.ManagerAUserId, groupA2Id));
        Assert.Equal(0, await tenant.CountPinsAsync(tenant.ManagerAUserId, tenant.GroupBId));
    }
}
