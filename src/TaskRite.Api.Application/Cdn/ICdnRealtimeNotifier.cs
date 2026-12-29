using TaskRite.Api.Application.Cdn.Models;

namespace TaskRite.Api.Application.Cdn;

public interface ICdnRealtimeNotifier
{
    Task FileUploadedAsync(int productId, CdnFileUploadedNotification notification, CancellationToken cancellationToken = default);
    Task FileDeletedAsync(CdnFileDeletedNotification notification, CancellationToken cancellationToken = default);
}

