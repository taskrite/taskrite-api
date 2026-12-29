using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskBranchOperationTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void Branch_name_carries_the_operation_id()
    {
        var id = Guid.NewGuid();
        var operation = new TaskBranchOperation { OperationId = id, BranchName = TaskBranchOperation.NameBranch("task-7", id) };
        Assert.Equal($"task-7-tr-{id:N}", operation.BranchName);
        Assert.True(operation.OwnsBranchName());
        operation.OperationId = Guid.NewGuid();
        Assert.False(operation.OwnsBranchName());
    }

    [Fact]
    public void Creation_proof_format_is_stored_and_must_not_change()
    {
        var operation = new TaskBranchOperation { OperationId = Guid.Empty, MappingHash = [1, 255], BranchName = "b" };
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("00000000000000000000000000000000\n01FF\nb\n" + Sha)));
        Assert.Equal(expected, operation.HashCreationProof(Sha));
    }

    [Fact]
    public void Expected_revision_has_the_client_format()
    {
        var operation = new TaskBranchOperation { ExpectedVersion = [0, 0, 0, 0, 0, 0, 1, 171] };
        Assert.Equal("0x00000000000001AB", operation.FormatExpectedRevision());
        Assert.True(TaskBranchOperation.IsRevision(operation.FormatExpectedRevision()));
        Assert.False(TaskBranchOperation.IsRevision("0x1AB"));
        Assert.False(TaskBranchOperation.IsRevision("0x00000000000001AB\n"));
    }

    [Theory]
    [InlineData(Sha, true)]
    [InlineData(Sha + "0123456789abcdef01234567", true)]
    [InlineData("0123456", false)]
    [InlineData(null, false)]
    public void Only_full_commit_ids_are_accepted(string? sha, bool valid) => Assert.Equal(valid, TaskBranchOperation.IsCommitSha(sha));

    [Theory]
    [InlineData("feature/login_2", true)]
    [InlineData("-x", false)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData("a b", false)]
    [InlineData("a..b", false)]
    public void Branch_prefix_is_limited_to_safe_characters(string prefix, bool valid) => Assert.Equal(valid, TaskBranchWorkflow.IsValidBranchPrefix(prefix));

    [Fact]
    public void Branch_prefix_length_is_limited()
    {
        Assert.True(TaskBranchWorkflow.IsValidBranchPrefix(new string('a', 150)));
        Assert.False(TaskBranchWorkflow.IsValidBranchPrefix(new string('a', 151)));
    }

    [Theory]
    [InlineData("Unknown", null, null, "remote_ownership_unproven")]
    [InlineData("Unknown", null, Sha, null)]
    [InlineData("Unknown", "other", Sha, "remote_sha_changed")]
    [InlineData("Denied", null, Sha, "prior_authority_denial")]
    [InlineData("Denied", Sha, null, null)]
    public void Found_branch_is_linked_only_with_approval_or_acknowledged_creation(string state, string? approved, string? acknowledged, string? problem) =>
        Assert.Equal(problem, TaskBranchRecovery.FindOwnershipProblem(state, approved, acknowledged, Sha));

    [Fact]
    public void Operator_decision_is_checked_in_a_fixed_order()
    {
        var valid = new BranchRecoveryDecision("0x0000000000000001", "ApproveLink", Sha, "ticket");
        TaskBranchRecovery.ValidateDecision(valid, isOriginalActor: true);
        TaskBranchRecovery.ValidateDecision(valid with { Action = "CloseRetained", Sha = null, ReviewRevision = "UNOBSERVED" }, isOriginalActor: false);

        AssertRejected(403, valid with { ReviewRevision = "" }, isOriginalActor: false);
        AssertRejected(428, valid with { ReviewRevision = "", Action = "x" });
        AssertRejected(400, valid with { ReviewRevision = "1" });
        AssertRejected(400, valid with { Action = "x" });
        AssertRejected(400, valid with { EvidenceReference = " " });
        AssertRejected(400, valid with { EvidenceReference = new string('e', 161) });
        AssertRejected(400, valid with { Sha = "0123456" });
    }

    [Fact]
    public void State_check_must_name_exactly_the_known_states()
    {
        const string check =
            "([State]='Rejected' OR [State]='Unknown' OR [State]='Denied' OR [State]='Conflict' OR [State]='Completed' OR [State]='RemoteSucceeded' OR [State]='Dispatching' OR [State]='Pending')";
        Assert.True(TaskBranchSchema.AllowsExactlyTheKnownStates(check));
        Assert.False(TaskBranchSchema.AllowsExactlyTheKnownStates(check.Replace("[State]='Pending'", "1=1")));
        Assert.False(TaskBranchSchema.AllowsExactlyTheKnownStates(check.Replace(" OR [State]='Pending'", "")));
    }

    private static void AssertRejected(int status, BranchRecoveryDecision decision, bool isOriginalActor = true) =>
        Assert.Equal(status, Assert.Throws<TaskConcurrencyException>(() => TaskBranchRecovery.ValidateDecision(decision, isOriginalActor)).Status);
}
