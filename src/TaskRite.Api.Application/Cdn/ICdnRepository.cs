using TaskRite.Api.Application.Cdn.Models;

namespace TaskRite.Api.Application.Cdn;

public interface ICdnRepository
{
    Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
    /// <summary>Runs <paramref name="save"/> and inserts the row in one transaction that also holds the account's storage quota.</summary>
    Task<int> InsertFileAtomicallyAsync(CdnStoredFile file, Func<CancellationToken, Task<string>> save, CancellationToken cancellationToken = default);
    Task<CdnStoredFile?> GetFileForDownloadAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FileItemDto>> GetFilesAsync(int productId, string? module, int? entityId, CancellationToken cancellationToken = default);
    Task<bool> CanDeleteFileAsync(CdnStoredFile file, int userId, CancellationToken cancellationToken = default);
    Task SoftDeleteFileAsync(int id, int productId, int userId, CancellationToken cancellationToken = default);
}
