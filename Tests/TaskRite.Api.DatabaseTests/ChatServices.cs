using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.DatabaseTests;

/// <summary>The chat services as the application composes them, with a recorder in place of SignalR and the message queue.</summary>
internal sealed class ChatServices
{
    public ChatServices(IConfiguration configuration)
    {
        var access = new ProductAccessService(configuration);
        WorkItems = new WorkItemAccessService(configuration, access);
        var users = new UserDisplayInfoProvider(configuration);
        Conversations = new(configuration, Realtime, access, WorkItems, Queries = new(configuration));
        Preferences = new(configuration, Realtime, access, WorkItems, Mutations = new(configuration));
        Groups = new(configuration, Realtime, access, WorkItems, new PassingRevoker());
        Activity = new(configuration, Realtime, users, WorkItems, Queries, NullLogger<ChatGroupActivityService>.Instance);
        Reactions = new(configuration);
        Messages = new(configuration, Realtime, WorkItems, Reactions);
        Sender = new(configuration, Realtime, users, Notifications, WorkItems, Mutations, NullLogger<ChatMessageSender>.Instance);
        Pins = new(configuration, Realtime, WorkItems);
        Search = new(configuration, access, WorkItems);
        ReactionService = new(Realtime, WorkItems, Reactions);
        Polls = new(configuration);
        PollService = new(Realtime, WorkItems, Polls);
        Tasks = new(configuration, WorkItems);
        Tickets = new(configuration, WorkItems);
        CallSummaries = new(configuration, Realtime, users, Queries, NullLogger<CallSummaryWriter>.Instance);
        Presence = new(configuration);
    }

    public RecordingRealtime Realtime { get; } = new();
    public RecordingDispatcher Notifications { get; } = new();
    public WorkItemAccessService WorkItems { get; }
    public ChatQueryRepository Queries { get; }
    public ChatMutationRepository Mutations { get; }
    public ChatConversationService Conversations { get; }
    public ChatConversationPreferenceService Preferences { get; }
    public ChatGroupService Groups { get; }
    public ChatGroupActivityService Activity { get; }
    public ChatReactionRepository Reactions { get; }
    public ChatMessageService Messages { get; }
    public ChatMessageSender Sender { get; }
    public ChatMessagePinService Pins { get; }
    public ChatMessageSearchService Search { get; }
    public ChatReactionService ReactionService { get; }
    public ChatPollRepository Polls { get; }
    public ChatPollService PollService { get; }
    public ChatTaskShareService Tasks { get; }
    public ChatSupportTicketShareService Tickets { get; }
    public CallSummaryWriter CallSummaries { get; }
    public ChatPresenceStore Presence { get; }

    public async Task<int> SendAsync(ChatCaller caller, int groupId, string text, int? replyTo = null, bool threadOnly = false)
        => int.Parse(
            (await Sender.SendAsync(
                caller,
                new SendMessageDto { GroupId = groupId, Message = text, ReplyToMessageId = replyTo, ThreadOnly = threadOnly },
                default)).Result.Ok().id);

    public async Task<GroupListItemDto> ConversationAsync(ChatCaller caller, int productId, int groupId)
        => (await Conversations.GetConversationsAsync(caller, productId, default)).Ok().Single(group => group.id == groupId);
}

/// <summary>A product with a group conversation of its owner and one more member.</summary>
internal sealed record ChatScene(TestProduct Product, ChatCaller Owner, ChatCaller Member, int GroupId)
{
    public static async Task<ChatScene> CreateAsync(TestDatabase test, ChatServices chat)
    {
        var owner = await CallerAsync(test);
        var product = await test.Data.ProductAsync(owner.UserId);
        var member = await CallerAsync(test, product.Id);
        var group = await chat.Groups.CreateGroupAsync(owner, new CreateGroupDto { ProductId = product.Id, Name = "Takım", UserIds = [member.UserId] });
        return new(product, owner, member, group.Ok().Id);
    }

    /// <summary>A new user whose name can be mentioned; a member of the product when one is given.</summary>
    public static async Task<ChatCaller> CallerAsync(TestDatabase test, int? productId = null)
    {
        var username = TestData.Unique("u").Replace("-", "");
        var userId = await test.Data.UserAsync(username);
        if (productId.HasValue)
            await test.Data.MemberAsync(productId.Value, userId);
        return new ChatCaller(userId, username);
    }
}

internal static class ChatResults
{
    public static T Ok<T>(this ChatResult<T> result)
    {
        Assert.Null(result.Error);
        return result.Value!;
    }
}

internal sealed class RecordingDispatcher : INotificationDispatcher
{
    public ConcurrentQueue<CreateNotificationMessage> Messages { get; } = new();

    public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
    {
        Messages.Enqueue(message);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingRealtime : IRealtimeNotifier, IHubClients, IClientProxy
{
    public ConcurrentQueue<string> Methods { get; } = new();

    public IHubClients Clients => this;
    public IClientProxy All => this;
    public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
    public IClientProxy Client(string connectionId) => this;
    IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => this;
    public IClientProxy Group(string groupName) => this;
    public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
    public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
    public IClientProxy User(string userId) => this;
    public IClientProxy Users(IReadOnlyList<string> userIds) => this;

    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
    {
        Methods.Enqueue(method);
        return Task.CompletedTask;
    }
}

/// <summary>Runs the change; there are no realtime connections to close.</summary>
internal sealed class PassingRevoker : IRealtimeMembershipRevoker
{
    public Task<bool> RevokeProductAsync(int productId, int userId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default) => mutation();
    public Task<bool> RevokeDeletedProductAsync(int productId, Func<Task<bool>> mutation, CancellationToken cancellationToken = default) => mutation();
    public Task RevokeChatAsync(int groupId, int userId, Func<Task> mutation, CancellationToken cancellationToken = default) => mutation();
}
