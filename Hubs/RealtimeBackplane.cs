namespace TaskRite.Api.Hubs;

public static class RealtimeBackplane
{
    public static bool IsRedis(IConfiguration configuration)
    {
        var backplane = configuration["Realtime:Backplane"] ?? "InProcess";
        if (string.Equals(backplane, "Redis", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(backplane, "InProcess", StringComparison.OrdinalIgnoreCase))
            return false;
        throw new InvalidOperationException($"Realtime:Backplane '{backplane}' is not supported. Supported: InProcess, Redis.");
    }
}
