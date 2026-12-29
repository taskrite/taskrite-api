using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed class CdnRealtimeNotifier : ICdnRealtimeNotifier
{
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<CdnRealtimeNotifier> _logger;

    public CdnRealtimeNotifier(IRealtimeNotifier realtime, ILogger<CdnRealtimeNotifier> logger)
    {
        _realtime = realtime;
        _logger = logger;
    }

    public async Task FileUploadedAsync(int productId, CdnFileUploadedNotification notification, CancellationToken cancellationToken = default)
    {
        try
        {
            var file = notification.File;
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId)).SendAsync("CdnFileUploaded", new CdnRealtimeEvent(productId, file.Id, file.Module, file.EntityId,
                file.OriginalName, file.Url, file.MimeType, file.FileSize, file.UploadDate, file.UploaderName), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} SignalR CdnFileUploaded broadcast failed. ProductId={ProductId}, FileId={FileId}", FailureCode.Of(ex), productId, notification.File.Id);
        }
    }

    public async Task FileDeletedAsync(CdnFileDeletedNotification notification, CancellationToken cancellationToken = default)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(notification.ProductId)).SendAsync("CdnFileDeleted", new CdnRealtimeEvent(notification.ProductId, notification.Id, notification.Module, notification.EntityId), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} SignalR CdnFileDeleted broadcast failed. ProductId={ProductId}, FileId={FileId}", FailureCode.Of(ex), notification.ProductId, notification.Id);
        }
    }
}

