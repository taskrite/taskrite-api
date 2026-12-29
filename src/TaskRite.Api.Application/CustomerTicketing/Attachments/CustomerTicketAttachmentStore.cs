using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

/// <summary>
/// Validates, stores, opens and deletes ticket files within the account's plan limits. Callers decide who may do
/// so: nothing here checks access.
/// </summary>
public sealed class CustomerTicketAttachmentStore
{
    private const int BytesPerMegabyte = 1_048_576;
    private const int MaxNameLength = 200;
    private const string UnknownMimeType = "application/octet-stream";

    private readonly IBillingService _billing;
    private readonly ICustomerTicketAttachmentRepository _attachments;
    private readonly ICdnRepository _cdn;
    private readonly ICdnStorage _storage;

    public CustomerTicketAttachmentStore(
        IBillingService billing,
        ICustomerTicketAttachmentRepository attachments,
        ICdnRepository cdn,
        ICdnStorage storage)
    {
        _billing = billing;
        _attachments = attachments;
        _cdn = cdn;
        _storage = storage;
    }

    public async Task<CustomerTicketAttachmentPolicyDto> GetPolicyAsync(int productId, CancellationToken cancellationToken)
    {
        var maxBytes = CustomerTicketAttachmentRules.HardMaxBytes;
        var fileLimit = await _billing.CheckProductAccountLimitAsync(productId, BillingService.MaxUploadFileMetricKey, cancellationToken);
        if (fileLimit.LimitValue is { } fileMb)
            maxBytes = Math.Min(maxBytes, (long)fileMb * BytesPerMegabyte);

        long? remaining = null;
        var storage = await _billing.CheckProductAccountLimitAsync(productId, BillingService.StorageMetricKey, cancellationToken);
        if (storage.LimitValue is { } storageMb)
            remaining = Math.Max(0, ((long)storageMb - storage.UsedValue) * BytesPerMegabyte);

        return new CustomerTicketAttachmentPolicyDto
        {
            MaxFileBytes = remaining.HasValue ? Math.Min(maxBytes, remaining.Value) : maxBytes,
            RemainingStorageBytes = remaining,
            MaxFilesPerMessage = CustomerTicketAttachmentRules.MaxFilesPerMessage,
            AllowedExtensions = CustomerTicketAttachmentRules.AllowedTypes.Keys.ToArray()
        };
    }

    /// <summary>
    /// Stores the upload and completes <paramref name="attachment"/>, in which the caller has set where the file
    /// belongs and who uploads it (a portal customer has no user id).
    /// </summary>
    public async Task<OperationResult<CustomerTicketAttachmentDto>> StoreAsync(
        CustomerTicketAttachmentDto attachment, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(upload.OriginalName ?? "").Trim();
        if (upload.FileSize <= 0 || string.IsNullOrWhiteSpace(fileName))
            return OperationResult<CustomerTicketAttachmentDto>.Validation(CustomerTicketAttachmentRules.ErrorEmpty);

        var extension = Path.GetExtension(upload.OriginalName ?? "").ToLowerInvariant();
        attachment.Name = ShortenName(fileName, extension);
        attachment.MimeType = upload.MimeType;
        attachment.Size = upload.FileSize;

        var problem = FindTypeProblem(upload, extension)
            ?? await FindPlanProblemAsync(attachment.ProductId, upload.FileSize, cancellationToken);
        if (problem != null)
            return OperationResult<CustomerTicketAttachmentDto>.Validation(problem);

        // CDN_Files.Uploaded_By references dbo.Users; a portal customer is not a user, so the product
        // owner/manager is recorded as the storage actor. Who really uploaded stays in UploadedByType.
        var storageActor = attachment.UploadedByUserId ?? await _attachments.GetProductActorUserIdAsync(attachment.ProductId, cancellationToken);
        if (storageActor is null or <= 0)
            return OperationResult<CustomerTicketAttachmentDto>.Validation(CustomerTicketAttachmentRules.ErrorUnavailable);

        try
        {
            attachment.CdnFileId = await SaveFileAsync(attachment, upload, extension, storageActor.Value, cancellationToken);
        }
        catch (AccountQuotaExceededException error)
        {
            return OperationResult<CustomerTicketAttachmentDto>.Validation(
                error.Message.Contains("file", StringComparison.OrdinalIgnoreCase)
                    ? CustomerTicketAttachmentRules.ErrorFileTooLarge
                    : CustomerTicketAttachmentRules.ErrorStorageFull);
        }

        attachment.Key = CustomerTicketAttachmentRules.NewKey();
        attachment.CreatedAt = DateTime.UtcNow;
        try
        {
            attachment.Id = await _attachments.InsertAsync(attachment, cancellationToken);
        }
        catch
        {
            // Release the stored bytes (and the quota they consume) if the binding row could not be written.
            await _cdn.SoftDeleteFileAsync(attachment.CdnFileId, attachment.ProductId, storageActor.Value, CancellationToken.None);
            throw;
        }

        return OperationResult<CustomerTicketAttachmentDto>.Success(attachment);
    }

    public async Task<OperationResult<CustomerTicketAttachmentDownload>> OpenAsync(CustomerTicketAttachmentDto attachment, CancellationToken cancellationToken)
    {
        var file = await _cdn.GetFileForDownloadAsync(attachment.CdnFileId, cancellationToken);
        if (file == null
            || file.ProductId != attachment.ProductId
            || !string.Equals(file.Module, CustomerTicketAttachmentRules.Module, StringComparison.Ordinal)
            || !IsInTicketStorageScope(file.FilePath, file.ProductId))
        {
            return OperationResult<CustomerTicketAttachmentDownload>.NotFound();
        }

        var content = await _storage.OpenReadAsync(file.FilePath, cancellationToken);
        if (content == null)
            return OperationResult<CustomerTicketAttachmentDownload>.NotFound();

        return OperationResult<CustomerTicketAttachmentDownload>.Success(new CustomerTicketAttachmentDownload
        {
            Name = attachment.Name,
            MimeType = string.IsNullOrWhiteSpace(attachment.MimeType) ? UnknownMimeType : attachment.MimeType,
            Content = content
        });
    }

    public async Task DeleteAsync(CustomerTicketAttachmentDto attachment, int userId, CancellationToken cancellationToken)
    {
        await _attachments.SoftDeleteAsync(attachment.Id, cancellationToken);
        await _cdn.SoftDeleteFileAsync(attachment.CdnFileId, attachment.ProductId, userId, cancellationToken);
    }

    private static string? FindTypeProblem(CustomerTicketAttachmentUpload upload, string extension)
    {
        if (!CustomerTicketAttachmentRules.AllowedTypes.TryGetValue(extension, out var mimeTypes)
            || !mimeTypes.Contains(upload.MimeType, StringComparer.OrdinalIgnoreCase))
        {
            return CustomerTicketAttachmentRules.ErrorType;
        }
        return CdnUploadPolicy.IsFileSignatureValid(extension, upload.HeaderBytes) ? null : CustomerTicketAttachmentRules.ErrorContent;
    }

    /// <summary>Fast, friendly pre-check; the authoritative check runs inside the storage transaction.</summary>
    private async Task<string?> FindPlanProblemAsync(int productId, long fileSize, CancellationToken cancellationToken)
    {
        if (fileSize > CustomerTicketAttachmentRules.HardMaxBytes)
            return CustomerTicketAttachmentRules.ErrorFileTooLarge;

        var quota = await _billing.CheckProductAccountStorageLimitAsync(productId, fileSize, cancellationToken);
        if (quota.IsAllowed)
            return null;
        return quota.MetricKey == BillingService.MaxUploadFileMetricKey
            ? CustomerTicketAttachmentRules.ErrorFileTooLarge
            : CustomerTicketAttachmentRules.ErrorStorageFull;
    }

    private Task<int> SaveFileAsync(
        CustomerTicketAttachmentDto attachment, CustomerTicketAttachmentUpload upload, string extension, int storageActor, CancellationToken cancellationToken)
    {
        var storedName = $"{Guid.NewGuid():N}{extension}";
        var file = new CdnStoredFile
        {
            ProductId = attachment.ProductId,
            UploadedBy = storageActor,
            Module = CustomerTicketAttachmentRules.Module,
            EntityId = attachment.TicketId,
            OriginalName = attachment.Name,
            StoredName = storedName,
            FilePath = string.Empty,
            MimeType = upload.MimeType,
            FileSize = upload.FileSize
        };

        return _cdn.InsertFileAtomicallyAsync(
            file,
            token => _storage.SaveAsync(CustomerTicketAttachmentRules.Module, attachment.ProductId, storedName, WriteCompleteFileAsync, token),
            cancellationToken);

        async Task WriteCompleteFileAsync(Stream stream, CancellationToken token)
        {
            await upload.WriteToStreamAsync(stream, token);
            if (stream.Length != upload.FileSize)
                throw new InvalidOperationException("Upload size does not match metadata.");
        }
    }

    /// <summary>Same storage-scope rule CdnService applies: an R2 key must sit under this module and product.</summary>
    private static bool IsInTicketStorageScope(string filePath, int productId)
        => !PrivateObjectKey.IsReference(filePath)
            || filePath.StartsWith($"r2:v1/cdn/{CustomerTicketAttachmentRules.Module}/{productId}/", StringComparison.Ordinal);

    private static string ShortenName(string fileName, string extension)
        => fileName.Length > MaxNameLength ? fileName[..(MaxNameLength - extension.Length)] + extension : fileName;
}
