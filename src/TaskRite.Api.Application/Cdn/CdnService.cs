using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Cdn;

public sealed class CdnService : ICdnService
{
    private const string NoProductAccess = "You do not have access to this product";

    private readonly IBillingService _billingService;
    private readonly ICdnRepository _repository;
    private readonly ICdnStorage _storage;
    private readonly ICdnRealtimeNotifier _notifier;
    private readonly CdnEntityAuthorizer _entityAuthorizer;

    public CdnService(IBillingService billingService, ICdnRepository repository, ICdnStorage storage, ICdnRealtimeNotifier notifier, CdnEntityAuthorizer entityAuthorizer)
    {
        _billingService = billingService;
        _repository = repository;
        _storage = storage;
        _notifier = notifier;
        _entityAuthorizer = entityAuthorizer;
    }

    public async Task<OperationResult<FileUploadResponseDto>> UploadAsync(int userId, CdnUploadRequest request, CancellationToken cancellationToken = default)
    {
        var problem = userId <= 0 ? "Invalid token" : CdnUploadPolicy.FindProblem(request);
        if (problem != null)
            return OperationResult<FileUploadResponseDto>.Validation(problem);

        if (!await _repository.HasProductAccessAsync(request.ProductId, userId, cancellationToken))
            return OperationResult<FileUploadResponseDto>.Unauthorized(NoProductAccess);

        var entityAccess = await _entityAuthorizer.AuthorizeAsync(userId, request.ProductId, request.Module, request.EntityId, cancellationToken);
        if (entityAccess == EntityAuthorizationStatus.Forbidden)
            return OperationResult<FileUploadResponseDto>.Forbidden("You do not have permission to upload files to this record");
        if (entityAccess != EntityAuthorizationStatus.Allowed)
            return OperationResult<FileUploadResponseDto>.Validation("Invalid record relation");

        // A repeated upload may already be stored, so a request with an idempotency key is only refused by the
        // authoritative quota check inside the storage transaction.
        var quota = await _billingService.CheckProductAccountStorageLimitAsync(request.ProductId, request.FileSize, cancellationToken);
        if (!quota.IsAllowed && !request.UploadRequestId.HasValue)
            return OperationResult<FileUploadResponseDto>.Validation(quota.Message ?? "Storage quota exceeded.");

        var extension = Path.GetExtension(request.OriginalName).ToLowerInvariant();
        if (!CdnUploadPolicy.IsFileSignatureValid(extension, request.HeaderBytes))
            return OperationResult<FileUploadResponseDto>.Validation("Invalid file content");

        var file = new CdnStoredFile
        {
            ProductId = request.ProductId,
            UploadRequestId = request.UploadRequestId,
            UploadedBy = userId,
            Module = request.Module,
            EntityId = request.EntityId,
            OriginalName = Path.GetFileName(request.OriginalName),
            StoredName = $"{Guid.NewGuid():N}{extension}",
            FilePath = string.Empty,
            MimeType = request.MimeType,
            FileSize = request.FileSize
        };

        int fileId;
        try
        {
            fileId = await StoreAsync(file, request.WriteToStreamAsync, cancellationToken);
        }
        catch (AccountQuotaExceededException ex)
        {
            return OperationResult<FileUploadResponseDto>.Validation(ex.Message);
        }

        var response = new FileUploadResponseDto
        {
            Id = fileId,
            OriginalName = file.OriginalName,
            Module = file.Module,
            EntityId = file.EntityId,
            Url = $"/api/cdn/file/{fileId}",
            MimeType = file.MimeType,
            FileSize = file.FileSize,
            UploadDate = TurkeyTime.Now.ToString("yyyy-MM-dd HH:mm"),
            UploaderName = string.Empty
        };
        await _notifier.FileUploadedAsync(file.ProductId, new CdnFileUploadedNotification { File = response }, cancellationToken);
        return OperationResult<FileUploadResponseDto>.Success(response);
    }

    public async Task<OperationResult<CdnDownloadResult>> DownloadAsync(int userId, int id, CancellationToken cancellationToken = default)
    {
        var readable = await FindReadableFileAsync(userId, id, cancellationToken);
        if (!readable.Succeeded)
            return RefuseDownload(readable);

        var file = readable.Value!;
        var bytes = await _storage.ReadAsync(file.FilePath, cancellationToken);
        return bytes == null
            ? OperationResult<CdnDownloadResult>.NotFound()
            : OperationResult<CdnDownloadResult>.Success(new CdnDownloadResult { OriginalName = file.OriginalName, MimeType = file.MimeType, Bytes = bytes });
    }

    public async Task<OperationResult<CdnDownloadResult>> StreamDownloadAsync(int userId, int id, CancellationToken cancellationToken = default)
    {
        var readable = await FindReadableFileAsync(userId, id, cancellationToken);
        if (!readable.Succeeded)
            return RefuseDownload(readable);

        var file = readable.Value!;
        var content = await _storage.OpenReadAsync(file.FilePath, cancellationToken);
        return content == null
            ? OperationResult<CdnDownloadResult>.NotFound()
            : OperationResult<CdnDownloadResult>.Success(new CdnDownloadResult { OriginalName = file.OriginalName, MimeType = file.MimeType, Content = content });
    }

    public async Task<OperationResult<IReadOnlyList<FileItemDto>>> GetFilesAsync(int userId, int productId, string? module, int? entityId, CancellationToken cancellationToken = default)
    {
        if (productId <= 0)
            return OperationResult<IReadOnlyList<FileItemDto>>.Validation("Product ID is required");
        if (module != null && !CdnModules.IsCdnApiModule(module))
            return OperationResult<IReadOnlyList<FileItemDto>>.Validation("Invalid module name");
        if (userId <= 0)
            return OperationResult<IReadOnlyList<FileItemDto>>.Unauthorized();
        if (!await _repository.HasProductAccessAsync(productId, userId, cancellationToken))
            return OperationResult<IReadOnlyList<FileItemDto>>.Unauthorized(NoProductAccess);

        if (entityId.HasValue)
        {
            var entityAccess = await _entityAuthorizer.AuthorizeAsync(userId, productId, module, entityId, cancellationToken);
            if (entityAccess == EntityAuthorizationStatus.NotFound)
                return OperationResult<IReadOnlyList<FileItemDto>>.NotFound();
            if (entityAccess != EntityAuthorizationStatus.Allowed)
                return OperationResult<IReadOnlyList<FileItemDto>>.Forbidden("You do not have permission to view the files of this record");
        }

        var files = await _repository.GetFilesAsync(productId, module, entityId, cancellationToken);
        var authorizedFiles = new List<FileItemDto>(files.Count);
        foreach (var file in files)
        {
            var fileAccess = await _entityAuthorizer.AuthorizeAsync(userId, productId, file.module, file.entityId, cancellationToken);
            if (fileAccess == EntityAuthorizationStatus.Allowed)
                authorizedFiles.Add(file);
        }

        return OperationResult<IReadOnlyList<FileItemDto>>.Success(authorizedFiles);
    }

    public async Task<OperationResult<CdnSuccessResponseDto>> DeleteAsync(int userId, int id, int productId, CancellationToken cancellationToken = default)
    {
        if (productId <= 0)
            return OperationResult<CdnSuccessResponseDto>.Validation("Product ID is required");
        if (userId <= 0)
            return OperationResult<CdnSuccessResponseDto>.Unauthorized();

        var file = await _repository.GetFileForDownloadAsync(id, cancellationToken);
        if (file == null || file.ProductId != productId)
            return OperationResult<CdnSuccessResponseDto>.NotFound("File not found or you do not have permission to delete it");
        if (!await _repository.HasProductAccessAsync(file.ProductId, userId, cancellationToken))
            return OperationResult<CdnSuccessResponseDto>.Unauthorized(NoProductAccess);

        var entityAccess = await _entityAuthorizer.AuthorizeAsync(userId, file.ProductId, file.Module, file.EntityId, cancellationToken);
        if (entityAccess != EntityAuthorizationStatus.Allowed || !await _repository.CanDeleteFileAsync(file, userId, cancellationToken))
            return OperationResult<CdnSuccessResponseDto>.Forbidden("You do not have permission to delete files");

        await _repository.SoftDeleteFileAsync(id, file.ProductId, userId, cancellationToken);
        await _notifier.FileDeletedAsync(new CdnFileDeletedNotification
        {
            Id = id,
            ProductId = file.ProductId,
            Module = file.Module,
            EntityId = file.EntityId
        }, cancellationToken);

        return OperationResult<CdnSuccessResponseDto>.Success(new CdnSuccessResponseDto
        {
            Message = "File deleted",
            Success = true
        });
    }

    /// <summary>Saves the content and its row together. Content that ends up without a row is removed again.</summary>
    private async Task<int> StoreAsync(CdnStoredFile file, Func<Stream, CancellationToken, Task> writeContentAsync, CancellationToken cancellationToken)
    {
        string? savedPath = null;
        try
        {
            return await _repository.InsertFileAtomicallyAsync(file, SaveContentAsync, cancellationToken);
        }
        catch (UploadCommitUncertainException)
        {
            // Deleting here could remove the file of an already committed row after a transport failure.
            // Reconciliation preserves referenced files and eventually removes an uncommitted orphan.
            throw;
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(savedPath))
                await _storage.DeleteIfExistsAsync(savedPath, CancellationToken.None);
            throw;
        }

        async Task<string> SaveContentAsync(CancellationToken token)
        {
            savedPath = await _storage.SaveAsync(file.Module, file.ProductId, file.StoredName, WriteCompleteFileAsync, token);
            return savedPath;
        }

        async Task WriteCompleteFileAsync(Stream stream, CancellationToken token)
        {
            await writeContentAsync(stream, token);
            if (stream.Length != file.FileSize)
                throw new InvalidOperationException("Upload size does not match metadata.");
        }
    }

    /// <summary>Every check a download needs. The file code alone never grants access.</summary>
    private async Task<OperationResult<CdnStoredFile>> FindReadableFileAsync(int userId, int id, CancellationToken cancellationToken)
    {
        if (userId <= 0)
            return OperationResult<CdnStoredFile>.Unauthorized();

        var file = await _repository.GetFileForDownloadAsync(id, cancellationToken);
        if (file == null)
            return OperationResult<CdnStoredFile>.NotFound();
        if (!await _repository.HasProductAccessAsync(file.ProductId, userId, cancellationToken))
            return OperationResult<CdnStoredFile>.Unauthorized(NoProductAccess);

        var entityAccess = await _entityAuthorizer.AuthorizeAsync(userId, file.ProductId, file.Module, file.EntityId, cancellationToken);
        if (entityAccess == EntityAuthorizationStatus.NotFound)
            return OperationResult<CdnStoredFile>.NotFound();
        if (entityAccess != EntityAuthorizationStatus.Allowed)
            return OperationResult<CdnStoredFile>.Forbidden("You do not have access to this file");

        return IsInStorageScope(file)
            ? OperationResult<CdnStoredFile>.Success(file)
            : OperationResult<CdnStoredFile>.NotFound();
    }

    /// <summary>An R2 object must sit under the file's own module and product, or under its own migration folder.</summary>
    private static bool IsInStorageScope(CdnStoredFile file)
        => !PrivateObjectKey.IsReference(file.FilePath)
            || file.FilePath.StartsWith($"r2:v1/cdn/{file.Module}/{file.ProductId}/", StringComparison.Ordinal)
            || file.FilePath.StartsWith($"r2:v1/cdn/migration/{file.Id}/", StringComparison.Ordinal);

    private static OperationResult<CdnDownloadResult> RefuseDownload(OperationResult<CdnStoredFile> refused) => refused.ErrorType switch
    {
        OperationErrorType.Unauthorized => OperationResult<CdnDownloadResult>.Unauthorized(refused.Message),
        OperationErrorType.Forbidden => OperationResult<CdnDownloadResult>.Forbidden(refused.Message),
        _ => OperationResult<CdnDownloadResult>.NotFound(refused.Message)
    };
}
