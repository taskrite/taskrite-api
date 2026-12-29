using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Infrastructure.Calls;

internal static class CallRules
{
    /// <summary>Refuses a call operation with a message the client may show.</summary>
    public static void Require(bool condition, string message = "Invalid call action.")
    {
        if (!condition)
            throw new HubException(message);
    }
}
