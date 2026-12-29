using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;

namespace TaskRite.Api.Infrastructure.Billing;

/// <summary>Plan prices and account currency, read the same way by billing and checkout.</summary>
internal static class BillingPlanQueries
{
    // Monthly price in the requested currency; plans without such a price fall back to their own.
    private const string PricedPlanColumns = @"
                p.Id,
                p.Code,
                p.Name,
                COALESCE(pp.Amount, p.PriceMonthlyDecimal, 0) AS PriceMonthlyDecimal,
                COALESCE(pp.Currency, p.Currency, @Currency, 'TRY') AS Currency,
                COALESCE(pp.BillingPeriod, 'Monthly') AS BillingPeriod
            FROM dbo.Plans p
            LEFT JOIN dbo.PlanPrices pp ON pp.PlanId = p.Id
                  AND pp.IsActive = 1
                  AND pp.Currency = COALESCE(NULLIF(@Currency, ''), p.Currency, 'TRY')
                  AND pp.BillingPeriod = 'Monthly'";

    public static Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(DbConnection connection, string planCode, string? currency, CancellationToken cancellationToken)
        => connection.QueryFirstOrDefaultAsync<BillingPlanSummaryDto>(new CommandDefinition($@"
            SELECT {PricedPlanColumns}
            WHERE p.Code = @PlanCode AND p.IsActive = 1;",
            new { PlanCode = planCode, Currency = BillingCurrency.Normalize(currency) }, cancellationToken: cancellationToken));

    public static async Task<IReadOnlyCollection<BillingPlanSummaryDto>> GetActivePlansAsync(DbConnection connection, string? currency, CancellationToken cancellationToken)
    {
        var plans = await connection.QueryAsync<BillingPlanSummaryDto>(new CommandDefinition($@"
            SELECT {PricedPlanColumns}
            WHERE p.IsActive = 1
            ORDER BY COALESCE(pp.Amount, p.PriceMonthlyDecimal, 0), p.Id;",
            new { Currency = BillingCurrency.Normalize(currency) }, cancellationToken: cancellationToken));
        return plans.ToArray();
    }

    public static async Task<string> GetAccountCurrencyAsync(DbConnection connection, int accountId, CancellationToken cancellationToken)
    {
        var currency = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(@"
            SELECT COALESCE(NULLIF(BillingCurrency, ''), 'TRY')
            FROM dbo.Accounts
            WHERE Id = @AccountId;",
            new { AccountId = accountId }, cancellationToken: cancellationToken));
        return BillingCurrency.Normalize(currency);
    }
}
