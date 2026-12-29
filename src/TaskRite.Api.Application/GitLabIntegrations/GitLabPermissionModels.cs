namespace TaskRite.Api.Application.GitLabIntegrations;

public sealed class GitLabPermissionDefinitionDto
{
    public string Key { get; set; } = "";
    public string Category { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class GitLabPermissionValueDto
{
    public string Permission { get; set; } = "";
    public string State { get; set; } = GitLabPermissionStates.Deny;
}

public sealed class GitLabEffectivePermissionDto
{
    public string Permission { get; set; } = "";
    public bool Allowed { get; set; }
    public string State { get; set; } = GitLabPermissionStates.Deny;
    public string Source { get; set; } = "default";
    public int? ConfigId { get; set; }
}

public sealed class GitLabPermissionSetDto
{
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public int? ConfigId { get; set; }
    public List<GitLabPermissionValueDto> Permissions { get; set; } = new();
    public List<GitLabEffectivePermissionDto> EffectivePermissions { get; set; } = new();
}

public sealed class UpdateGitLabPermissionsRequest
{
    public int ProductId { get; set; }
    public int UserId { get; set; }
    public int? ConfigId { get; set; }
    public List<GitLabPermissionValueDto> Permissions { get; set; } = new();
}

public sealed record GitLabEffectiveConfigDto(int ConfigId, IReadOnlyCollection<GitLabEffectivePermissionDto> Permissions);

public sealed record GitLabEffectiveConfigSummaryDto(int ContractVersion, int ProductId, int UserId, IReadOnlyCollection<GitLabEffectiveConfigDto> Configs);
