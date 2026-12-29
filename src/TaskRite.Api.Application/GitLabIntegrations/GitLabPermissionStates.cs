namespace TaskRite.Api.Application.GitLabIntegrations;

public static class GitLabPermissionStates
{
    public const string Inherit = "inherit";
    public const string Allow = "allow";
    public const string Deny = "deny";

    public static bool IsValidProductState(string? state)
    {
        return string.Equals(state, Allow, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(state, Deny, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsValidRepositoryState(string? state)
    {
        return string.Equals(state, Inherit, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(state, Allow, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(state, Deny, StringComparison.OrdinalIgnoreCase);
    }
}
