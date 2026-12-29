using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Cdn;

public interface ICdnService
{
    Task<OperationResult<FileUploadResponseDto>> UploadAsync(int userId, CdnUploadRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult<CdnDownloadResult>> DownloadAsync(int userId, int id, CancellationToken cancellationToken = default);
    Task<OperationResult<CdnDownloadResult>> StreamDownloadAsync(int userId, int id, CancellationToken cancellationToken = default)
        => DownloadAsync(userId, id, cancellationToken);
    Task<OperationResult<IReadOnlyList<FileItemDto>>> GetFilesAsync(int userId, int productId, string? module, int? entityId, CancellationToken cancellationToken = default);
    Task<OperationResult<CdnSuccessResponseDto>> DeleteAsync(int userId, int id, int productId, CancellationToken cancellationToken = default);
}


