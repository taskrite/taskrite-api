namespace TaskRite.Api.Application.GitLabIntegrations;

public static class GitLabTokenInput
{
    // Only explicit UI mask/sentinel values are treated as unchanged. Never echo a stored secret.
    public static bool IsUnchanged(string? value)
    {
        var token = value?.Trim();
        return string.IsNullOrEmpty(token) || token.All(c => c is '*' or '•' or '●')
            || token is "[REDACTED]" or "[UNCHANGED]";
    }
}
