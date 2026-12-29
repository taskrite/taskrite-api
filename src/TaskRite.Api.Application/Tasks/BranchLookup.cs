namespace TaskRite.Api.Application.Tasks;

public sealed record BranchLookup(string State, string? BranchName = null, string? Sha = null);
