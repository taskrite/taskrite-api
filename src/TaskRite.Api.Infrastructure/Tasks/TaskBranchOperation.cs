using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaskRite.Api.Application.GitLabIntegrations;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>
/// One row of <c>TaskBranchOperationsV1</c>: a request to create a GitLab branch for one version of a task.
/// It is stored before GitLab is called, so an unknown outcome can be looked up later and is never repeated blindly.
/// </summary>
internal sealed class TaskBranchOperation
{
    public Guid OperationId { get; set; }
    public int TaskId { get; set; }
    public int ProductId { get; set; }
    public int ActorUserId { get; set; }
    public byte[] ExpectedVersion { get; set; } = [];
    public byte[] RequestHash { get; set; } = [];
    public int ConfigId { get; set; }
    public byte[] MappingHash { get; set; } = [];
    public string BranchName { get; set; } = "";
    public string State { get; set; } = "";
    public string? RemoteSha { get; set; }
    public bool? RemoteCreated { get; set; }
    public string? CompletedRevision { get; set; }

    /// <summary>The task revision the request was made against, in the form clients send it.</summary>
    internal string FormatExpectedRevision() => "0x" + Convert.ToHexString(ExpectedVersion);

    /// <summary>The operation id ends the branch name, so a branch found later can be tied to the operation that asked for it.</summary>
    internal static string NameBranch(string prefix, Guid operationId) => prefix + "-tr-" + operationId.ToString("N");

    internal bool OwnsBranchName() => BranchName.EndsWith(NameBranch("", OperationId), StringComparison.Ordinal);

    /// <summary>Ties the SHA GitLab returned for the new branch to this operation, so a stored SHA alone is not taken as proof.</summary>
    internal string HashCreationProof(string sha) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        OperationId.ToString("N") + "\n" + Convert.ToHexString(MappingHash) + "\n" + BranchName + "\n" + sha)));

    /// <summary>True while the GitLab connection still is the one the operation was admitted with.</summary>
    internal bool IsPinnedTo(ProductGitIntegrationRecord mapping) => CryptographicOperations.FixedTimeEquals(HashMapping(mapping), MappingHash);

    // Stored with the operation: the members and their order must not change.
    internal static byte[] HashMapping(ProductGitIntegrationRecord mapping) => SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        new { mapping.Id, mapping.ProductId, mapping.Provider, mapping.BaseUrl, mapping.ProjectId, mapping.DefaultBranch, mapping.IsActive })));

    /// <summary>A full SHA-1 or SHA-256 commit id.</summary>
    internal static bool IsCommitSha(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9a-fA-F]{40}(?:[0-9a-fA-F]{24})?\z");

    /// <summary>A row version as clients send it: 0x and 16 hexadecimal digits.</summary>
    internal static bool IsRevision(string value) => Regex.IsMatch(value, @"\A0x[0-9A-Fa-f]{16}\z");
}
