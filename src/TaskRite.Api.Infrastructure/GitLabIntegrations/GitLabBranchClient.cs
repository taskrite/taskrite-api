using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Common.Observability;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

public sealed class GitLabBranchClient(GitLabProjectConnector projects, TaskRiteMetrics metrics) : IGitLabBranchClient
{
    private const string FallbackDefaultBranch = "main";
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(5);
    // SHA-1 (40 hex digits) or SHA-256 (64 hex digits).
    private static readonly Regex CommitSha = new(@"\A[0-9a-fA-F]{40}(?:[0-9a-fA-F]{24})?\z");

    public async Task<List<GitLabBranchDto>> GetBranchesAsync(int productId, int configId)
    {
        var project = await projects.OpenAsync(productId, configId);
        if (project == null)
            return [];

        using var json = await project.GetJsonAsync("/repository/branches?per_page=100");
        if (json == null || json.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return json.RootElement.EnumerateArray()
            .Select(MapBranch)
            .OrderByDescending(branch => branch.IsDefault)
            .ThenBy(branch => branch.Name)
            .ToList();
    }

    public async Task<List<TaskGitCommitDto>> GetBranchCommitsAsync(int productId, string branchName, int? gitLabConfigId = null)
    {
        var project = await projects.OpenAsync(productId, gitLabConfigId);
        if (project == null)
            return [];

        using var json = await project.GetJsonAsync($"/repository/commits?ref_name={Uri.EscapeDataString(branchName)}&per_page=20");
        return json == null
            ? []
            : json.RootElement.EnumerateArray().Select(GitLabCommitMapper.MapBranchCommit).ToList();
    }

    public async Task<List<TaskGitCommitDto>> GetBranchCommitsSinceAsync(int productId, string branchName, string branchStartSha, int? gitLabConfigId = null)
    {
        var project = await projects.OpenWithPrivateTokenAsync(productId, gitLabConfigId);
        if (project == null)
            return [];

        var from = Uri.EscapeDataString(branchStartSha);
        var to = Uri.EscapeDataString(branchName);
        using var json = await project.GetJsonAsync($"/repository/compare?from={from}&to={to}&straight=true");
        if (json == null || !json.RootElement.TryGetProperty("commits", out var commits) || commits.ValueKind != JsonValueKind.Array)
            return [];

        // GitLab lists the oldest commit first.
        return commits.EnumerateArray().Select(GitLabCommitMapper.MapComparedCommit).Reverse().ToList();
    }

    public async Task<string?> GetCommitDiffAsync(int productId, string branchName, string sha, int? gitLabConfigId = null)
    {
        if (!GitLabCommitId.IsValid(sha))
            return null;

        var project = await projects.OpenWithPrivateTokenAsync(productId, gitLabConfigId);
        if (project == null)
            return null;

        using var json = await project.GetJsonAsync($"/repository/commits/{sha}/diff");
        if (json == null)
            return null;

        var fileDiffs = json.RootElement.EnumerateArray().Select(item =>
        {
            var oldPath = GitLabJson.GetString(item, "old_path") ?? "";
            var newPath = GitLabJson.GetString(item, "new_path") ?? "";
            var diff = GitLabJson.GetString(item, "diff") ?? "";
            return $"--- {oldPath}\n+++ {newPath}\n{diff}";
        });
        return string.Join("\n\n", fileDiffs);
    }

    public async Task<GitLabBranchCreateResult?> CreateBranchIfConfiguredAsync(int productId, string branchName, int? gitLabConfigId = null, string? refName = null)
    {
        var project = await projects.OpenWithPrivateTokenAsync(productId, gitLabConfigId);
        return project == null ? null : await CreateBranchAsync(project, branchName, refName);
    }

    public async Task<GitLabBranchCreateResult?> CreateBranchWithPinnedConfigAsync(ProductGitIntegrationRecord config, string branchName, string? refName = null)
        => GitLabProjectConnector.IsUsable(config)
            ? await CreateBranchAsync(projects.OpenWithPrivateToken(config), branchName, refName)
            : null;

    private async Task<GitLabBranchCreateResult> CreateBranchAsync(GitLabProject project, string branchName, string? refName)
    {
        var preExistingSha = await GetBranchHeadShaAsync(project, branchName);
        if (!string.IsNullOrWhiteSpace(preExistingSha))
            return ExistingBranch(branchName, preExistingSha);

        var form = new Dictionary<string, string>
        {
            ["branch"] = branchName,
            ["ref"] = StartingRef(project.Config, refName)
        };

        HttpResponseMessage response;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            response = await project.PostAsync("/repository/branches", form);
            stopwatch.Stop();
            metrics.RecordGitLabRequest("create_branch", response.IsSuccessStatusCode ? "success" : "failure", stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            metrics.RecordGitLabRequest("create_branch", "failure", 0);
            // GitLab may have created the branch before the connection broke, so look before reporting a failure.
            var ambiguousCreateSha = await GetBranchHeadShaAsync(project, branchName);
            return string.IsNullOrWhiteSpace(ambiguousCreateSha)
                ? FailedCreate(branchName, "Unknown")
                : ExistingBranch(branchName, ambiguousCreateSha);
        }

        using (response)
            return await ReadCreateResponseAsync(project, branchName, response);
    }

    private static async Task<GitLabBranchCreateResult> ReadCreateResponseAsync(GitLabProject project, string branchName, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode)
            return CreatedBranch(branchName, response.StatusCode, body);

        if (response.StatusCode == HttpStatusCode.BadRequest && body.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            return ExistingBranch(branchName, await GetBranchHeadShaAsync(project, branchName));

        return FailedCreate(branchName, (int)response.StatusCode >= 500 ? "Unknown" : "Rejected");
    }

    private static GitLabBranchCreateResult CreatedBranch(string branchName, HttpStatusCode status, string body)
    {
        using var json = JsonDocument.Parse(body);
        var startSha = HeadSha(json.RootElement);
        var isIdentityVerified = status == HttpStatusCode.Created
            && GitLabJson.GetString(json.RootElement, "name") == branchName
            && startSha is not null
            && CommitSha.IsMatch(startSha);

        return new GitLabBranchCreateResult
        {
            Success = true,
            RemoteBranchCreated = true,
            // Success alone is not proof: the durable branch workflow links a branch only when its identity is verified.
            RemoteOutcome = isIdentityVerified ? "CreatedIdentityVerified" : "Unknown",
            BranchName = branchName,
            StartSha = startSha
        };
    }

    private static GitLabBranchCreateResult ExistingBranch(string branchName, string? headSha) => new()
    {
        Success = true,
        RemoteBranchCreated = false,
        BranchName = branchName,
        StartSha = headSha
    };

    private static GitLabBranchCreateResult FailedCreate(string branchName, string outcome) => new()
    {
        Success = false,
        RemoteOutcome = outcome,
        RemoteBranchCreated = false,
        BranchName = branchName,
        StartSha = null
    };

    private static string StartingRef(ProductGitIntegrationRecord config, string? refName)
    {
        if (!string.IsNullOrWhiteSpace(refName))
            return refName;
        return string.IsNullOrWhiteSpace(config.DefaultBranch) ? FallbackDefaultBranch : config.DefaultBranch;
    }

    private static async Task<string?> GetBranchHeadShaAsync(GitLabProject project, string branchName)
    {
        using var json = await project.GetJsonAsync(BranchPath(branchName));
        return json == null ? null : HeadSha(json.RootElement);
    }

    public async Task<BranchLookup> LookupBranchWithPinnedConfigAsync(ProductGitIntegrationRecord config, string branchName, CancellationToken ct = default)
    {
        if (!GitLabProjectConnector.IsUsable(config))
            return new("Unknown");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LookupTimeout);
        var project = projects.OpenWithPrivateToken(config);
        try
        {
            using var response = await project.GetAsync(BranchPath(branchName), timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new("NotFound");
            if (!response.IsSuccessStatusCode)
                return new("Unknown");

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var name = GitLabJson.GetString(json.RootElement, "name");
            var sha = HeadSha(json.RootElement);
            return name == branchName && sha is not null && CommitSha.IsMatch(sha)
                ? new("Found", name, sha)
                : new("Unknown");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("Unknown"); }
        catch (HttpRequestException) { return new("Unknown"); }
        catch (JsonException) { return new("Unknown"); }
    }

    private static string BranchPath(string branchName) => $"/repository/branches/{Uri.EscapeDataString(branchName)}";

    private static string? HeadSha(JsonElement branch)
        => branch.TryGetProperty("commit", out var commit) ? GitLabJson.GetString(commit, "id") : null;

    private static GitLabBranchDto MapBranch(JsonElement item) => new()
    {
        Name = GitLabJson.GetString(item, "name") ?? "",
        IsDefault = GitLabJson.ReadBoolean(item, "default") ?? false,
        IsProtected = GitLabJson.ReadBoolean(item, "protected") ?? false,
        CommitSha = GitLabJson.GetString(GitLabJson.ReadObject(item, "commit"), "id")
    };
}
