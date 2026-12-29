using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Auth;

namespace TaskRite.Api.Hubs;

public sealed class SessionAuthorizationHubFilter(IAuthSessionValidator sessions) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!await sessions.IsActiveAsync(context.Context.User, context.Context.ConnectionAborted))
        {
            context.Context.Abort();
            throw new HubException("Authentication session expired or revoked.");
        }

        return await next(context);
    }
}
