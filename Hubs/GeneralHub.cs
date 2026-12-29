using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Hubs;

[Authorize]
public partial class GeneralHub : Hub
{
    public const int MaxJoinGroupsBatch = 200;
    private const string GroupForbidden = "You do not have access to this group.";
    private const string InvalidGroupSelection = "Invalid chat group selection.";
    private const string NotCallableByClients = "This method cannot be called by the client.";

    private readonly IClusterPresence? _cluster;
    private readonly ChatPresenceRegistry _presence;
    private readonly IUserDisplayInfoProvider _userDisplay;
    private readonly IProductAccessService _productAccess;
    private readonly ChatPresenceStore _presenceStore;
    private readonly ILogger<GeneralHub> _logger;
    private readonly TaskRiteMetrics _metrics;

    // From the access token; it never changes during a connection.
    private int UserId =>
        int.TryParse(
            Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? Context.User?.FindFirst("sub")?.Value,
            out var id) ? id : 0;

    // Read from the database when the client connects.
    private string Username => Context.Items["Username"]?.ToString() ?? string.Empty;

    public GeneralHub(
        IUserDisplayInfoProvider userDisplay,
        IProductAccessService productAccess,
        ChatPresenceStore presenceStore,
        ILogger<GeneralHub> logger,
        TaskRiteMetrics metrics,
        ChatPresenceRegistry presence,
        IClusterPresence? cluster = null)
    {
        _cluster = cluster;
        _userDisplay = userDisplay;
        _logger = logger;
        _metrics = metrics;
        _presence = presence;
        _productAccess = productAccess;
        _presenceStore = presenceStore;
    }

    private Task<bool> HasProductAccessAsync(int productId)
        => _productAccess.HasAccessAsync(productId, UserId, Context.ConnectionAborted);

    private async Task<bool> CanAccessGroupAsync(int groupId)
    {
        var authorization = Context.GetHttpContext()!.RequestServices.GetRequiredService<IRealtimeGroupAuthorization>();
        return await authorization.AuthorizeAsync(SignalRGroupNames.Chat(groupId), UserId, Context.ConnectionAborted) != null;
    }

    public override async Task OnConnectedAsync()
    {
        _metrics.SignalRConnected();
        _logger.LogDebug("SignalR connected. ConnectionId={ConnectionId}", Context.ConnectionId);

        if (UserId > 0)
        {
            try
            {
                var userInfo = await _userDisplay.GetUserDisplayInfoAsync(UserId);
                Context.Items["DisplayName"] = userInfo.DisplayName;
                Context.Items["Username"] = await _presenceStore.GetUsernameAsync(UserId);
                _logger.LogDebug("SignalR user authenticated. UserId={UserId}, ConnectionId={ConnectionId}", UserId, Context.ConnectionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FailureType={FailureType} Failed to fetch SignalR user profile. UserId={UserId}, ConnectionId={ConnectionId}", FailureCode.Of(ex), UserId, Context.ConnectionId);
            }
        }
        else
        {
            _logger.LogWarning("SignalR connected without a valid user id. ConnectionId={ConnectionId}", Context.ConnectionId);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await ClearSupportReplyPresence();
        // The lifetime manager owns connection/presence cleanup.
        _metrics.SignalRDisconnected();
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinGroup(int groupId)
    {
        if (!await CanAccessGroupAsync(groupId))
            throw new HubException(GroupForbidden);
        await PrepareGroupPresenceAsync();
        await Groups.AddToGroupAsync(Context.ConnectionId, SignalRGroupNames.Chat(groupId));
        // The lifetime manager updates presence atomically with group membership.
    }

    /// <summary>
    /// Joins many conversations in one call: the sidebar joins every conversation it lists, which
    /// took one round trip per conversation. Each conversation is authorized exactly as JoinGroup
    /// authorizes it; one the caller may not join is left out of the result instead of failing the
    /// rest. Returns the ids joined.
    /// </summary>
    public async Task<int[]> JoinGroups(int[] groupIds)
    {
        if (groupIds == null || groupIds.Length == 0)
            return [];
        if (groupIds.Length > MaxJoinGroupsBatch)
            throw new HubException(InvalidGroupSelection);
        var candidates = groupIds.Where(id => id > 0).Distinct().ToArray();
        var allowed = new List<int>(candidates.Length);
        foreach (var groupId in candidates)
            if (await CanAccessGroupAsync(groupId))
                allowed.Add(groupId);
        if (allowed.Count == 0)
            return [];
        await PrepareGroupPresenceAsync();
        var joined = new List<int>(allowed.Count);
        foreach (var groupId in allowed)
        {
            try
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, SignalRGroupNames.Chat(groupId));
                joined.Add(groupId);
            }
            catch (HubException)
            {
                // Access changed between the check and the join; the client retries on its next refresh.
            }
        }
        return joined.ToArray();
    }

    private async Task PrepareGroupPresenceAsync()
    {
        var username = Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            username = await _presenceStore.GetUsernameAsync(UserId);
            if (string.IsNullOrWhiteSpace(username))
                throw new HubException("User profile not found.");
            Context.Items["Username"] = username;
        }
        var preference = await _presenceStore.GetAvailabilityAsync(UserId);
        var preferenceChange = _presence.SetPreference(UserId, username, preference.Preference, preference.Version);
        if (_cluster != null)
            await _cluster.PublishPreferenceAsync(UserId, username, preference.Preference, preference.Version);
        if (preferenceChange != null)
            await PublishPresenceAsync(preferenceChange);
    }

    public async Task LeaveGroup(int groupId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, SignalRGroupNames.Chat(groupId));
        // Presence removal is coordinated by the lifetime manager.
    }

    public async Task<PresenceSnapshot> GetPresenceSnapshot(int[] groupIds)
    {
        if (groupIds == null || groupIds.Length == 0 || groupIds.Length > MaxJoinGroupsBatch)
            throw new HubException(InvalidGroupSelection);
        var distinctIds = groupIds.Distinct().ToArray();
        if (distinctIds.Any(id => id <= 0))
            throw new HubException(GroupForbidden);

        // One conversation the caller may not see refuses the whole snapshot.
        var users = await _presenceStore.GetMembersAsync(UserId, distinctIds, Context.ConnectionAborted)
            ?? throw new HubException(GroupForbidden);
        var distinctUsers = users.DistinctBy(user => user.UserId).ToArray();
        IReadOnlySet<int> elsewhere = new HashSet<int>();
        if (_cluster != null)
        {
            try
            { elsewhere = await _cluster.OnlineElsewhereAsync(distinctUsers.Select(user => user.UserId).ToArray(), Context.ConnectionAborted); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning("Cluster presence unavailable for snapshot. FailureType={FailureType}", FailureCode.Of(ex)); }
        }
        return _presence.Snapshot(distinctUsers, elsewhere);
    }

    private async Task PublishPresenceAsync(PresenceChange change)
    {
        try
        {
            await ChatPresenceBroadcaster.AnnounceAsync(Clients, await _presenceStore.GetActiveConversationIdsAsync(change.UserId), change);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Presence broadcast failed for user {UserId}", FailureCode.Of(ex), change.UserId);
        }
    }

    public async Task JoinProductGroup(int productId)
    {
        try
        {
            if (!await HasProductAccessAsync(productId))
            {
                _logger.LogWarning("JoinProductGroup denied. UserId={UserId}, ProductId={ProductId}, ConnectionId={ConnectionId}", UserId, productId, Context.ConnectionId);
                throw new HubException("You do not have access to this product.");
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, SignalRGroupNames.Product(productId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} JoinProductGroup failed. UserId={UserId}, ProductId={ProductId}, ConnectionId={ConnectionId}", FailureCode.Of(ex), UserId, productId, Context.ConnectionId);
            throw;
        }
    }

    public async Task LeaveProductGroup(int productId)
    {
        try
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, SignalRGroupNames.Product(productId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} LeaveProductGroup failed. UserId={UserId}, ProductId={ProductId}, ConnectionId={ConnectionId}", FailureCode.Of(ex), UserId, productId, Context.ConnectionId);
            throw;
        }
    }

    public async Task SendMessage(
        int groupId,
        string message,
        int? replyToMessageId = null,
        string? replyToMessage = null,
        string? replyToUsername = null,
        string? replyToName = null,
        string? replyToSurname = null)
    {
        if (Context.User?.Identity?.IsAuthenticated != true || !await CanAccessGroupAsync(groupId))
            throw new HubException("chat_forbidden");

        await using var scope = Context.GetHttpContext()!.RequestServices.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<IChatMessageSender>();
        // Older clients still send the quoted message; only its id is used.
        var outcome = await sender.SendAsync(
            ChatCaller.From(Context.User),
            new SendMessageDto { GroupId = groupId, Message = message, ReplyToMessageId = replyToMessageId },
            Context.ConnectionAborted);
        if (outcome.Result.Error is { } error)
            throw new HubException(error.Kind switch
            {
                ChatErrorKind.Forbidden or ChatErrorKind.Unauthorized => "chat_forbidden",
                ChatErrorKind.Invalid => "chat_message_invalid",
                _ => "chat_send_failed"
            });
    }

    public async Task SendTypingIndicator(int groupId, bool isTyping)
    {
        if (!await CanAccessGroupAsync(groupId))
            throw new HubException(GroupForbidden);

        await Clients.Group(SignalRGroupNames.Chat(groupId))
            .SendAsync("UserTyping", new UserTypingDto
            {
                GroupId = groupId,
                Username = Username,
                IsTyping = isTyping
            });
    }

    // Notifications come from the server only. The methods stay so that an old client gets a clear refusal.

    public Task SendPersonalNotification(int userId, string title, string content, string category = "notification", string? icon = null, string? actionUrl = null)
        => throw new HubException(NotCallableByClients);

    public Task SendGroupNotification(List<int> userIds, string title, string content, string category = "notification", string? icon = null, string? actionUrl = null)
        => throw new HubException(NotCallableByClients);

    public Task SendProductNotification(int productId, string title, string content, string category = "notification", string? icon = null, string? actionUrl = null)
        => throw new HubException(NotCallableByClients);

    // Reactions are broadcast by ChatReactionService after they are persisted. A client-supplied broadcast could
    // announce a reaction that never happened (any message id, emoji or username), so it is refused.
    public Task BroadcastReaction(int groupId, int messageId, string emoji, string action)
        => throw new HubException(NotCallableByClients);
}

