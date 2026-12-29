using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Controllers;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.IntegrationTests;

internal sealed class ChatServiceTestHost
{
    private readonly SqlServerIntegrationFixture _fixture;

    public ChatServiceTestHost(SqlServerIntegrationFixture fixture)
    {
        _fixture = fixture;
        Hub = new RecordingHubContext<GeneralHub>();
        Notifications = new RecordingNotificationDispatcher();
    }

    public RecordingHubContext<GeneralHub> Hub { get; }
    public RecordingNotificationDispatcher Notifications { get; }

    public ChatController Create(int userId, string username)
        => Compose(
            _fixture.Configuration,
            Hub,
            Notifications,
            new ProductAccessService(_fixture.Configuration),
            userId,
            username);

    /// <summary>The chat endpoints on top of the real services, as the application composes them.</summary>
    public static ChatController Compose(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        INotificationDispatcher notifications,
        IProductAccessService productAccess,
        int userId,
        string username,
        IRealtimeMembershipRevoker? revoker = null)
    {
        var workItemAccess = new WorkItemAccessService(configuration, productAccess);
        var userDisplay = new UserDisplayInfoProvider(configuration);
        var mutations = new ChatMutationRepository(configuration);
        var queries = new ChatQueryRepository(configuration);
        var reactions = new ChatReactionRepository(configuration);

        return new ChatController(
            new ChatConversationService(configuration, realtime, productAccess, workItemAccess, queries),
            new ChatConversationPreferenceService(configuration, realtime, productAccess, workItemAccess, mutations),
            new ChatGroupService(configuration, realtime, productAccess, workItemAccess, revoker),
            new ChatGroupActivityService(
                configuration,
                realtime,
                userDisplay,
                workItemAccess,
                queries,
                NullLogger<ChatGroupActivityService>.Instance),
            new ChatMessageService(configuration, realtime, workItemAccess, reactions),
            new ChatMessageSender(
                configuration,
                realtime,
                userDisplay,
                notifications,
                workItemAccess,
                mutations,
                NullLogger<ChatMessageSender>.Instance),
            new ChatMessagePinService(configuration, realtime, workItemAccess),
            new ChatMessageSearchService(configuration, productAccess, workItemAccess),
            new ChatReactionService(realtime, workItemAccess, reactions),
            new ChatPollService(realtime, workItemAccess, new ChatPollRepository(configuration)),
            new ChatTaskShareService(configuration, workItemAccess),
            new ChatSupportTicketShareService(configuration, workItemAccess))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        new Claim(ClaimTypes.Name, username)
                    ], "IntegrationTest"))
                }
            }
        };
    }
}

internal sealed class RecordingNotificationDispatcher : INotificationDispatcher
{
    public int DispatchCount { get; private set; }
    public List<CreateNotificationMessage> Messages { get; } = new();

    public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
    {
        DispatchCount++;
        Messages.Add(message);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingHubContext<THub> : IHubContext<THub>, IRealtimeNotifier where THub : Hub
{
    public RecordingHubContext()
    {
        Clients = new RecordingHubClients();
        Groups = new NoopGroupManager();
    }

    public RecordingHubClients Clients { get; }
    IHubClients IHubContext<THub>.Clients => Clients;
    IHubClients IRealtimeNotifier.Clients => Clients;
    public IGroupManager Groups { get; }

    public int SendCount => Clients.Proxy.SendCount;
}

internal sealed class RecordingHubClients : IHubClients
{
    public RecordingClientProxy Proxy { get; } = new();

    public IClientProxy All => Proxy;
    public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy;
    public IClientProxy Client(string connectionId) => Proxy;
    public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy;
    public IClientProxy Group(string groupName) => Proxy;
    public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy;
    public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy;
    public IClientProxy User(string userId) => Proxy;
    public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy;
}

internal sealed class RecordingClientProxy : IClientProxy
{
    public int SendCount { get; private set; }
    public List<string> Methods { get; } = new();

    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
    {
        SendCount++;
        Methods.Add(method);
        return Task.CompletedTask;
    }
}

internal sealed class NoopGroupManager : IGroupManager
{
    public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
