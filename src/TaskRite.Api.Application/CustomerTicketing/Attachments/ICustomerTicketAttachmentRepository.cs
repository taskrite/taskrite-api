namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

public interface ICustomerTicketAttachmentRepository
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
    Task<int> InsertAsync(CustomerTicketAttachmentDto attachment, CancellationToken cancellationToken = default);
    Task<CustomerTicketAttachmentDto?> GetByKeyAsync(string key, CancellationToken cancellationToken = default);
    Task<int> CountPendingAsync(int productId, int customerId, string uploadedByType, CancellationToken cancellationToken = default);
    /// <summary>Counts the given keys that are still pending (unlinked, not deleted) and match <paramref name="scope"/>.</summary>
    Task<int> CountLinkableAsync(IReadOnlyCollection<string> keys, AttachmentLinkScope scope, CancellationToken cancellationToken = default);
    Task SoftDeleteAsync(int attachmentId, CancellationToken cancellationToken = default);
    /// <summary>
    /// A real user that CDN_Files can reference (Uploaded_By / Deleted_By are FKs to dbo.Users) when the
    /// actor is a portal customer: the product owner, else its manager. Null when the product has neither.
    /// </summary>
    Task<int?> GetProductActorUserIdAsync(int productId, CancellationToken cancellationToken = default);
}
