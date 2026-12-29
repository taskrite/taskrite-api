using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Hubs;

public class NameUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        // JWT'deki NameIdentifier claim'ini kullan
        return connection.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }
}
