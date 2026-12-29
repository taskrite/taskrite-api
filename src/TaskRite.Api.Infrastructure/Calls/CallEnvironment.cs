namespace TaskRite.Api.Infrastructure.Calls;

public static class CallEnvironment
{
    // Compose/systemd process variables take precedence. Only this feature's keys are loaded.
    // Intentionally no expansion, shell execution or logging of values.
    public static void Load(string path)
    {
        if (!File.Exists(path))
            return;
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            var split = trimmed.IndexOf('=');
            if (split <= 0)
                continue;
            var key = trimmed[..split].Trim();
            if (!(key.StartsWith("CLOUDFLARE_TURN_", StringComparison.Ordinal) || key.StartsWith("TASKRITE_CALLS_", StringComparison.Ordinal)
                || key is "CLOUDFLARE_ACCOUNT_ID" or "CLOUDFLARE_ANALYTICS_API_TOKEN"))
                continue;
            if (Environment.GetEnvironmentVariable(key) is not null)
                continue;
            var value = trimmed[(split + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            Environment.SetEnvironmentVariable(key, value);
        }
    }
}
