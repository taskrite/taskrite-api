using System.Data.Common;
using TaskRite.Api.Application.DeliveryControl.Models;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

public interface IDeliveryFollowupOutbox
{
    Task AppendAsync(DbConnection connection, DbTransaction transaction, DeliveryFollowup request, string kind, Guid operation, CancellationToken ct);
}
