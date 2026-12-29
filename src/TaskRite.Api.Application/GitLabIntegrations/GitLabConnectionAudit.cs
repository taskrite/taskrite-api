using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Audit.Models;

namespace TaskRite.Api.Application.GitLabIntegrations;

/// <summary>Turns a change of a product's GitLab connections into audit entries. Token values never appear in them.</summary>
public static class GitLabConnectionAudit
{
    private const string RedactedToken = "[REDACTED]";

    public static AuditLogEntryRequest ForRemoval(int productId, ProductGitIntegrationDto removed)
        => Entry(
            productId,
            AuditActions.GitLabConnectionRemoved,
            removed,
            new Dictionary<string, object?> { ["config"] = SafeValues(removed) },
            new Dictionary<string, object?>(),
            ["config"]);

    public static IReadOnlyList<AuditLogEntryRequest> ForSave(
        int productId,
        IReadOnlyCollection<ProductGitIntegrationDto> before,
        IReadOnlyCollection<ProductGitIntegrationDto> after,
        IReadOnlyCollection<ProductGitIntegrationItemRequest> requested)
    {
        var beforeById = before.ToDictionary(config => config.Id);
        var entries = new List<AuditLogEntryRequest>();
        foreach (var current in after)
        {
            if (beforeById.TryGetValue(current.Id, out var previous))
                entries.AddRange(ForUpdate(productId, previous, current, FindRequestItem(current, requested)));
            else
                entries.Add(ForCreation(productId, current));
        }

        return entries;
    }

    private static AuditLogEntryRequest ForCreation(int productId, ProductGitIntegrationDto created)
        => Entry(productId, AuditActions.GitLabConnectionCreated, created, new Dictionary<string, object?>(), SafeValues(created), ["config"]);

    // One general entry with every changed field, then one entry for each change that has its own audit action.
    private static IEnumerable<AuditLogEntryRequest> ForUpdate(
        int productId,
        ProductGitIntegrationDto before,
        ProductGitIntegrationDto after,
        ProductGitIntegrationItemRequest? requested)
    {
        var changes = new FieldChanges();
        changes.Compare("baseUrl", before.BaseUrl, after.BaseUrl);
        changes.Compare("projectName", before.ProjectName, after.ProjectName);
        changes.Compare("projectId", before.ProjectId, after.ProjectId);
        changes.Compare("defaultBranch", before.DefaultBranch, after.DefaultBranch);
        changes.Compare("isActive", before.IsActive, after.IsActive);

        var tokenReplaced = requested != null && !GitLabTokenInput.IsUnchanged(requested.PersonalAccessToken);
        if (tokenReplaced)
            changes.Add("personalAccessToken", RedactedToken, RedactedToken);

        if (changes.Fields.Count == 0)
            yield break;

        AuditLogEntryRequest Changed(string action, IReadOnlyCollection<string> fields, string severity = AuditSeverities.Warning)
            => Entry(productId, action, after, changes.OldValues, changes.NewValues, fields, severity);

        yield return Changed(AuditActions.GitLabConnectionUpdated, changes.Fields);

        if (before.IsActive != after.IsActive)
            yield return Changed(after.IsActive ? AuditActions.GitLabConnectionEnabled : AuditActions.GitLabConnectionDisabled, ["isActive"]);

        if (!string.Equals(before.DefaultBranch, after.DefaultBranch, StringComparison.Ordinal))
            yield return Changed(AuditActions.GitLabDefaultBranchChanged, ["defaultBranch"], AuditSeverities.Info);

        if (!string.Equals(before.ProjectId, after.ProjectId, StringComparison.Ordinal) ||
            !string.Equals(before.ProjectName, after.ProjectName, StringComparison.Ordinal))
            yield return Changed(AuditActions.GitLabProjectChanged, ["projectId", "projectName"]);

        if (tokenReplaced)
            yield return Changed(AuditActions.GitLabTokenReplaced, ["personalAccessToken"], AuditSeverities.Critical);
    }

    // A connection saved for the first time has no id in the request, so fall back to its address and project.
    private static ProductGitIntegrationItemRequest? FindRequestItem(ProductGitIntegrationDto saved, IReadOnlyCollection<ProductGitIntegrationItemRequest> requested)
        => requested.FirstOrDefault(item => item.Id == saved.Id)
            ?? requested.FirstOrDefault(item =>
                string.Equals(Normalize(item.BaseUrl), Normalize(saved.BaseUrl), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Normalize(item.ProjectId), Normalize(saved.ProjectId), StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().TrimEnd('/');

    private static AuditLogEntryRequest Entry(
        int productId,
        string action,
        ProductGitIntegrationDto config,
        Dictionary<string, object?> oldValues,
        Dictionary<string, object?> newValues,
        IReadOnlyCollection<string> changedFields,
        string severity = AuditSeverities.Warning)
        => new()
        {
            ProductId = productId,
            Action = action,
            EntityType = AuditEntityTypes.GitLabConnection,
            EntityId = config.Id.ToString(),
            EntityDisplayName = config.ProjectName ?? config.ProjectId,
            Severity = severity,
            OldValues = oldValues,
            NewValues = newValues,
            ChangedFields = changedFields,
            Metadata = new Dictionary<string, object?>
            {
                ["provider"] = "gitlab",
                ["configId"] = config.Id,
                ["projectId"] = config.ProjectId,
                ["projectName"] = config.ProjectName
            }
        };

    private static Dictionary<string, object?> SafeValues(ProductGitIntegrationDto config)
        => new()
        {
            ["id"] = config.Id,
            ["baseUrl"] = config.BaseUrl,
            ["projectName"] = config.ProjectName,
            ["projectId"] = config.ProjectId,
            ["defaultBranch"] = config.DefaultBranch,
            ["isActive"] = config.IsActive,
            ["hasToken"] = config.HasToken
        };

    private sealed class FieldChanges
    {
        internal Dictionary<string, object?> OldValues { get; } = new();
        internal Dictionary<string, object?> NewValues { get; } = new();
        internal List<string> Fields { get; } = new();

        public void Compare<T>(string field, T oldValue, T newValue)
        {
            if (!EqualityComparer<T>.Default.Equals(oldValue, newValue))
                Add(field, oldValue, newValue);
        }

        public void Add(string field, object? oldValue, object? newValue)
        {
            OldValues[field] = oldValue;
            NewValues[field] = newValue;
            Fields.Add(field);
        }
    }
}
