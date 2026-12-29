using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.ProductColumns.Models;

public sealed class DeleteProductColumnRequest
{
    /// <summary>The column that takes over the tasks. Required only when the deleted column has tasks.</summary>
    public int? DestinationColumnId { get; set; }
}

public enum ProductColumnDeleteStatus
{
    Deleted,
    Denied,
    DestinationRequired,
    DestinationInvalid
}

public sealed record ProductColumnDeleteOutcome(ProductColumnDeleteStatus Status, ProductColumnDeletion? Deletion = null);

/// <summary>A deleted column and the tasks that moved to the destination, which is null when there were none.</summary>
public sealed record ProductColumnDeletion(
    int Id,
    int ProductId,
    int? DestinationColumnId,
    IReadOnlyList<int> AffectedTaskIds,
    IReadOnlyList<TaskOrderRankDto> BoardRanks);
