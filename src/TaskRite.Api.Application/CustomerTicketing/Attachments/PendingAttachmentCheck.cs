namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

/// <summary>
/// Shared attachment rules for any new message: a limited number of files, and every key must be an unsent upload
/// of this uploader in this product, customer and ticket.
/// </summary>
internal static class PendingAttachmentCheck
{
    /// <summary>The error code for the client; null when the set is acceptable.</summary>
    public static async Task<string?> FindProblemAsync(
        ICustomerTicketAttachmentRepository? repository, IReadOnlyCollection<string> keys, AttachmentLinkScope scope, CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
            return null;
        if (keys.Count > CustomerTicketAttachmentRules.MaxFilesPerMessage)
            return CustomerTicketAttachmentRules.ErrorTooMany;
        if (repository == null || keys.Any(key => !CustomerTicketAttachmentRules.IsKey(key)))
            return CustomerTicketAttachmentRules.ErrorInvalid;

        var linkable = await repository.CountLinkableAsync(keys, scope, cancellationToken);
        return linkable == keys.Count ? null : CustomerTicketAttachmentRules.ErrorInvalid;
    }
}
