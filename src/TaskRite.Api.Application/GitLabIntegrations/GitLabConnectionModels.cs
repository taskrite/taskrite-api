using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.GitLabIntegrations;

public class ProductGitIntegrationDto
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Provider { get; set; } = "gitlab";
    public string BaseUrl { get; set; } = "";
    public string? ProjectName { get; set; }
    public string ProjectId { get; set; } = "";
    public string? DefaultBranch { get; set; }
    public bool IsActive { get; set; }
    public bool HasToken { get; set; }
}

public class ProductGitIntegrationRecord
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Provider { get; set; } = "gitlab";
    public string BaseUrl { get; set; } = "";
    public string? ProjectName { get; set; }
    public string ProjectId { get; set; } = "";
    [JsonIgnore]
    public string PersonalAccessToken { get; set; } = "";
    [JsonIgnore]
    public byte? TokenProtectionVersion { get; set; }
    [JsonIgnore]
    public byte[] TokenRowVersion { get; set; } = Array.Empty<byte>();
    public string? DefaultBranch { get; set; }
    public bool IsActive { get; set; }
}

public class ProductGitIntegrationItemRequest
{
    public int? Id { get; set; }
    public string BaseUrl { get; set; } = "";
    public string? ProjectName { get; set; }
    public string ProjectId { get; set; } = "";
    public string? PersonalAccessToken { get; set; }
    public string? DefaultBranch { get; set; }
    public bool IsActive { get; set; } = true;
}

public class UpsertProductGitIntegrationRequest
{
    public int ProductId { get; set; }
    public string? BaseUrl { get; set; }
    public string? ProjectName { get; set; }
    public string? ProjectId { get; set; }
    public string? PersonalAccessToken { get; set; }
    public string? DefaultBranch { get; set; }
    public bool IsActive { get; set; } = true;
    public List<ProductGitIntegrationItemRequest>? Configs { get; set; }
}

public sealed class GitLabIntegrationSuccessResponseDto
{
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}
