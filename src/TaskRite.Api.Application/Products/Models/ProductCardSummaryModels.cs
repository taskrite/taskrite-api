namespace TaskRite.Api.Application.Products.Models;

public sealed record ProductCardSummaryRequest(int AccountId, int[] ProductIds);

public sealed record ProductCardSummary(int ProductId, int PendingInvitations, bool InvitationsLoaded,
    int GitlabConnections, int ActiveGitlabConnections, bool GitlabLoaded, string[] GitlabProjectNames);

public sealed record ProductCardSummaryResult(int AccountId, IReadOnlyList<ProductCardSummary> Items);
