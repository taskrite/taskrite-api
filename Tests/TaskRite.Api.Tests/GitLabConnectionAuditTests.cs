using System.Text.Json;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabConnectionAuditTests
{
    private const int ProductId = 9;
    private const string Token = "synthetic-token-must-never-be-audited";

    [Fact]
    public void Save_records_creations_only_because_it_never_removes()
    {
        var entries = GitLabConnectionAudit.ForSave(ProductId, [Connection(1)], [Connection(2)], [Requested(null)]);

        var entry = Assert.Single(entries);
        Assert.Equal((AuditActions.GitLabConnectionCreated, "2", ProductId), (entry.Action, entry.EntityId, entry.ProductId));
    }

    [Fact]
    public void Unchanged_connection_is_not_recorded()
        => Assert.Empty(GitLabConnectionAudit.ForSave(ProductId, [Connection(1)], [Connection(1)], [Requested(1)]));

    [Fact]
    public void Update_records_one_general_entry_and_one_for_each_change_with_its_own_action()
    {
        var after = Connection(1);
        after.IsActive = false;
        after.DefaultBranch = "develop";
        after.ProjectName = "renamed";
        var request = Requested(1);
        request.PersonalAccessToken = Token;

        var entries = GitLabConnectionAudit.ForSave(ProductId, [Connection(1)], [after], [request]);

        Assert.Equal(
            [
                (AuditActions.GitLabConnectionUpdated, AuditSeverities.Warning),
                (AuditActions.GitLabConnectionDisabled, AuditSeverities.Warning),
                (AuditActions.GitLabDefaultBranchChanged, AuditSeverities.Info),
                (AuditActions.GitLabProjectChanged, AuditSeverities.Warning),
                (AuditActions.GitLabTokenReplaced, AuditSeverities.Critical)
            ],
            entries.Select(entry => (entry.Action, entry.Severity)));
        Assert.Equal(["projectName", "defaultBranch", "isActive", "personalAccessToken"], entries[0].ChangedFields);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(entries));
    }

    [Fact]
    public void Token_of_a_request_without_id_is_matched_by_address_and_project()
    {
        var request = Requested(null);
        request.BaseUrl = " https://GITLAB.fixture.test/ ";
        request.PersonalAccessToken = Token;

        var entries = GitLabConnectionAudit.ForSave(ProductId, [Connection(1)], [Connection(1)], [request]);

        Assert.Equal([AuditActions.GitLabConnectionUpdated, AuditActions.GitLabTokenReplaced], entries.Select(entry => entry.Action));
    }

    private static ProductGitIntegrationDto Connection(int id) => new()
    {
        Id = id,
        ProductId = ProductId,
        BaseUrl = "https://gitlab.fixture.test",
        ProjectName = "fixture",
        ProjectId = "42",
        DefaultBranch = "main",
        IsActive = true,
        HasToken = true
    };

    private static ProductGitIntegrationItemRequest Requested(int? id) => new()
    {
        Id = id,
        BaseUrl = "https://gitlab.fixture.test",
        ProjectName = "fixture",
        ProjectId = "42",
        DefaultBranch = "main",
        IsActive = true
    };
}
