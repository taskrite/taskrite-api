using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Infrastructure.Calls;

namespace TaskRite.Api.Hubs;

public partial class GeneralHub
{
    private CallRegistry Calls => Context.GetHttpContext()!.RequestServices.GetRequiredService<CallRegistry>();
    private ICallAccess CallAccess => Context.GetHttpContext()!.RequestServices.GetRequiredService<ICallAccess>();

    private void RequireCallIdentity()
    {
        if (UserId <= 0 || Context.User?.Identity?.IsAuthenticated != true ||
            !long.TryParse(Context.User.FindFirst("exp")?.Value, out var exp) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= exp)
            throw new HubException("Your call session has expired.");
    }

    private async Task LimitCalls(string policy = "calls-events", int limit = 300, int seconds = 10)
    {
        RequireCallIdentity();
        var limiter = Context.GetHttpContext()!.RequestServices.GetRequiredService<IDistributedRateLimiter>();
        var decision = await limiter.ConsumeAsync(policy, new[] { new RateLimitDimension("user", UserId.ToString()) },
            limit, TimeSpan.FromSeconds(seconds), Context.ConnectionAborted);
        if (!decision.IsAllowed || decision.StoreUnavailable)
            throw new HubException("The call request limit was exceeded or the service is unavailable.");
    }

    public async Task<CallAvailability> CallRegister(int accountId, int productId)
    {
        await LimitCalls("calls-register", 30, 60);
        await CallAccess.ValidateWorkspaceAsync(productId, accountId, UserId, Context.ConnectionAborted);
        if (Context.Items.TryGetValue("CallScope", out var old) && old is string previous)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, previous);
        var group = CallRegistry.Group(accountId, productId, UserId);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        await Groups.AddToGroupAsync(Context.ConnectionId, "calls:availability");
        Context.Items["CallScope"] = group;
        await Calls.SendPendingAsync(accountId, productId, UserId, Context.ConnectionId);
        return Calls.Availability;
    }

    public async Task<CallView> CallStart(int groupId, int productId, int accountId, string ownerToken)
    {
        await LimitCalls("calls-start", 5, 60);
        var conversation = await CallAccess.ReadAsync(groupId, productId, accountId, UserId, Context.ConnectionAborted);
        var result = Calls.Start(conversation, UserId, Context.ConnectionId, ownerToken);
        await Calls.NotifyAsync(result.Id);
        return result;
    }

    private async Task ValidateCall(Guid id)
    {
        await LimitCalls();
        var conversation = Calls.Conversation(id, UserId);
        await CallAccess.ReadAsync(conversation.GroupId, conversation.ProductId, conversation.AccountId, UserId, Context.ConnectionAborted);
    }

    public async Task<CallView?> CallGroupState(int groupId, int productId, int accountId)
    {
        await LimitCalls();
        var conversation = await CallAccess.ReadAsync(groupId, productId, accountId, UserId, Context.ConnectionAborted);
        if (!conversation.IsGroup)
            throw new HubException("A group chat is required.");
        return Calls.CurrentGroup(conversation, Context.ConnectionId, UserId);
    }

    public async Task<CallView> CallGroupJoin(int groupId, int productId, int accountId, string ownerToken)
    {
        await LimitCalls("calls-start", 5, 60);
        var conversation = await CallAccess.ReadAsync(groupId, productId, accountId, UserId, Context.ConnectionAborted);
        var result = Calls.Join(conversation, UserId, Context.ConnectionId, ownerToken);
        await Calls.NotifyAsync(result.Id);
        return result;
    }

    public async Task<CallView> CallGroupAccept(Guid id, string ownerToken)
    {
        await LimitCalls("calls-start", 5, 60);
        var scope = Calls.Conversation(id, UserId);
        var conversation = await CallAccess.ReadAsync(scope.GroupId, scope.ProductId, scope.AccountId, UserId, Context.ConnectionAborted);
        var result = Calls.Join(conversation, UserId, Context.ConnectionId, ownerToken, id);
        await Calls.NotifyAsync(id);
        return result;
    }

    public async Task<CallView> CallGroupRing(Guid id, int userId)
    {
        await ValidateCall(id);
        await LimitCalls("calls-ring", 20, 60);
        var result = Calls.Ring(id, UserId, Context.ConnectionId, userId);
        await Calls.NotifyAsync(id);
        return result;
    }

    public async Task<CallView> CallAction(Guid id, string action, string? ownerToken = null)
    {
        await ValidateCall(id);
        var result = Calls.Act(id, UserId, Context.ConnectionId, action, ownerToken);
        await Calls.NotifyAsync(id);
        return result;
    }

    public async Task<CallView> CallResume(Guid id, string ownerToken)
    {
        await ValidateCall(id);
        var result = Calls.Resume(id, UserId, Context.ConnectionId, ownerToken);
        await Calls.NotifyAsync(id);
        return result;
    }

    public async Task CallHeartbeat(Guid id)
    {
        await ValidateCall(id);
        Calls.Heartbeat(id, UserId, Context.ConnectionId);
    }

    public async Task CallSignal(CallSignal signal)
    {
        await ValidateCall(signal.CallId);
        var target = Calls.Signal(signal, UserId, Context.ConnectionId);
        var eventName = Calls.Conversation(signal.CallId, UserId).IsGroup ? "GroupCallSignal" : "CallSignal";
        await Clients.Client(target).SendAsync(eventName, signal with { FromUserId = UserId });
    }

    public async Task<TurnCredentials> CallCredentials(Guid id)
    {
        await ValidateCall(id);
        return await Calls.CredentialsAsync(id, UserId, Context.ConnectionId, Context.ConnectionAborted);
    }
}
