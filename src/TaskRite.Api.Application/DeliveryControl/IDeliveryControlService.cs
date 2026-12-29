using TaskRite.Api.Application.DeliveryControl.Models;

namespace TaskRite.Api.Application.DeliveryControl;

public interface IDeliveryControlService
{
    Task<DeliveryControlResponse> GetAsync(int productId, DeliveryControlRequest request, CancellationToken cancellationToken = default);
}
