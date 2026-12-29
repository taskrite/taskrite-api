using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Billing;

public interface IBillingService
{
    Task<OperationResult<BillingOverviewDto>> GetCurrentAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<AccountEntitlementsResponse>> GetCurrentEntitlementsAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<ChangePlanResultDto>> ChangeCurrentPlanAsync(ChangePlanRequestDto request, CancellationToken cancellationToken = default);
    Task<OperationResult<ChangePlanResultDto>> CompletePaymentCallbackAsync(BillingPaymentCallbackRequestDto request, CancellationToken cancellationToken = default);
    Task<BillingLimitCheck> CheckCurrentAccountLimitAsync(string metricKey, CancellationToken cancellationToken = default);
    Task<BillingLimitCheck> CheckProductAccountLimitAsync(int productId, string metricKey, CancellationToken cancellationToken = default);
    Task<BillingLimitCheck> CheckProductAccountStorageLimitAsync(int productId, long incomingFileBytes, CancellationToken cancellationToken = default);
    Task<BillingFeatureCheck> CheckProductAccountFeatureAsync(int productId, string featureKey, CancellationToken cancellationToken = default);
    Task<int?> GetCurrentAccountIdAsync(CancellationToken cancellationToken = default);
}
