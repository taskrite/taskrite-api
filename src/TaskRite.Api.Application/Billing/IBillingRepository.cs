using TaskRite.Api.Application.Billing.Models;

namespace TaskRite.Api.Application.Billing;

public interface IBillingRepository
{
    Task<BillingOverviewDto?> GetCurrentEntitlementsAsync(int userId, CancellationToken cancellationToken = default)
        => GetCurrentOverviewAsync(userId, cancellationToken);
    Task<BillingOverviewDto?> GetCurrentOverviewAsync(int userId, CancellationToken cancellationToken = default);
    Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default);
    Task<int?> GetAccountIdForProductAsync(int productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<BillingPlanSummaryDto>> GetActivePlansAsync(string? currency = null, CancellationToken cancellationToken = default);
    Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default);
    Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default);
    Task<BillingPaymentCompletionResult> CompleteOrderPaymentAsync(BillingPaymentCallbackCommand command, CancellationToken cancellationToken = default);
    Task<int?> GetPlanLimitAsync(int accountId, string metricKey, CancellationToken cancellationToken = default);
    Task<bool> IsPlanFeatureEnabledAsync(int accountId, string featureKey, CancellationToken cancellationToken = default);
    Task<int> CountUsageAsync(int accountId, string metricKey, CancellationToken cancellationToken = default);
    Task<int> CountEnterpriseUsageAsync(string metricKey, CancellationToken cancellationToken = default);
    Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default);
    Task<bool> ChangeAccountPlanAsync(int accountId, string planCode, int changedByUserId, CancellationToken cancellationToken = default);
}
