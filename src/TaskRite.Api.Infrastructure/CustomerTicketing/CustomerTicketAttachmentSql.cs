using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

/// <summary>Ticket files as part of a conversation: linking new uploads to a message and loading them with it.</summary>
internal static class CustomerTicketAttachmentSql
{
    public const string Projection = @"
        SELECT a.PublicKey AS ""key"", a.OriginalName AS Name, a.MimeType, a.FileSize AS Size, a.IsInternal, a.UploadedByType, a.CreatedAt,
               a.Id, a.ProductId, a.CustomerId, a.TicketId, a.MessageId, a.CdnFileId, a.UploadedByUserId
        FROM dbo.CustomerTicketAttachments a";

    public static string[] UsableKeys(IEnumerable<string>? keys)
        => CustomerTicketAttachmentRules.NormalizeKeys(keys).Where(CustomerTicketAttachmentRules.IsKey).ToArray();

    /// <summary>
    /// Binds pending uploads to a new message. Only the uploader's own unsent files of this product/ticket qualify;
    /// the caller validated the set beforehand. The uploader is a customer or, for operations, a user.
    /// </summary>
    public static async Task LinkPendingAsync(DbTransaction transaction, string[] attachmentKeys, int productId, int ticketId, int messageId,
        string uploadedByType, int uploaderId, bool isInternal, CancellationToken cancellationToken)
    {
        if (attachmentKeys.Length == 0)
            return;
        await transaction.Connection!.ExecuteAsync(new CommandDefinition(LinkPendingSql(uploadedByType, isInternal),
            new { AttachmentKeys = attachmentKeys, ProductId = productId, TicketId = ticketId, MessageId = messageId, UploaderId = uploaderId },
            transaction, cancellationToken: cancellationToken));
    }

    public static string LinkPendingSql(string uploadedByType, bool isInternal)
    {
        var uploaderColumn = uploadedByType == CustomerTicketSenderTypes.Operations ? "UploadedByUserId" : "CustomerId";
        return $@"
            UPDATE dbo.CustomerTicketAttachments
            SET MessageId = @MessageId, TicketId = @TicketId, IsInternal = {(isInternal ? 1 : 0)}
            WHERE PublicKey IN @AttachmentKeys
              AND ProductId = @ProductId
              AND UploadedByType = '{uploadedByType}'
              AND {uploaderColumn} = @UploaderId
              AND MessageId IS NULL
              AND IsDeleted = 0
              AND (TicketId IS NULL OR TicketId = @TicketId)";
    }

    /// <summary>Files of the tickets by message id. Files that were uploaded but not sent yet are left out.</summary>
    public static async Task<Dictionary<int, List<CustomerTicketAttachmentDto>>> LoadMessageAttachmentsAsync(
        DbConnection connection, IReadOnlyCollection<int> ticketIds, bool includeInternal, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        if (ticketIds.Count == 0)
            return new();
        var rows = await connection.QueryAsync<CustomerTicketAttachmentDto>(new CommandDefinition(
            Projection + @"
            WHERE a.TicketId IN @TicketIds AND a.MessageId IS NOT NULL AND a.IsDeleted = 0" + (includeInternal ? "" : " AND a.IsInternal = 0") + @"
            ORDER BY a.CreatedAt, a.Id",
            new { TicketIds = ticketIds.Distinct().ToArray() }, transaction: transaction, cancellationToken: cancellationToken));
        return rows.GroupBy(row => row.MessageId!.Value).ToDictionary(group => group.Key, group => group.ToList());
    }
}
