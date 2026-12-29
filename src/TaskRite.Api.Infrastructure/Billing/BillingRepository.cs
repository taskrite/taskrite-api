using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

public sealed partial class BillingRepository : IBillingRepository
{
    private const int RecentPaymentCount = 5;
    private static readonly string[] OverviewUsageMetrics = { "MaxProducts", "MaxUsers", "MaxDepartments", "StorageMb" };

    private readonly TaskRiteDatabase _database;
    private readonly IHttpContextAccessor? _httpContext;

    public BillingRepository(IConfiguration configuration, IHttpContextAccessor? httpContext = null)
    {
        _httpContext = httpContext;
        _database = TaskRiteDatabase.From(configuration);
    }

    public Task<BillingOverviewDto?> GetCurrentOverviewAsync(int userId, CancellationToken cancellationToken = default)
        => ReadCurrentOverviewAsync(userId, true, cancellationToken);

    public Task<BillingOverviewDto?> GetCurrentEntitlementsAsync(int userId, CancellationToken cancellationToken = default)
        => ReadCurrentOverviewAsync(userId, false, cancellationToken);

    private async Task<BillingOverviewDto?> ReadCurrentOverviewAsync(int userId, bool ownerOnly, CancellationToken cancellationToken)
    {
        var selectedAccountId = await GetAccountIdForUserAsync(userId, cancellationToken);
        if (!selectedAccountId.HasValue)
            return null;
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var d = _database.Dialect;
        var overview = await connection.QueryFirstOrDefaultAsync<BillingOverviewDto>(new CommandDefinition($@"
            SELECT {d.Top("1")}
                a.Id AS AccountId,
                a.Name AS AccountName,
                a.Slug AS AccountSlug,
                a.DeploymentType,
                p.Code AS PlanCode,
                p.Name AS PlanName,
                s.Status AS SubscriptionStatus,
                COALESCE(pp.Currency, a.BillingCurrency, p.Currency, 'TRY') AS Currency,
                COALESCE(pp.Amount, p.PriceMonthlyDecimal, 0) AS PriceMonthlyDecimal,
                COALESCE(pp.BillingPeriod, 'Monthly') AS BillingPeriod
            FROM dbo.AccountUsers au
            INNER JOIN dbo.Accounts a ON a.Id = au.AccountId
            LEFT JOIN dbo.Subscriptions s ON s.AccountId = a.Id AND s.Status IN ('active', 'trialing')
            LEFT JOIN dbo.Plans p ON p.Id = s.PlanId
            LEFT JOIN dbo.PlanPrices pp ON pp.PlanId = p.Id
                  AND pp.IsActive = 1
                  AND pp.Currency = COALESCE(a.BillingCurrency, p.Currency, 'TRY')
                  AND pp.BillingPeriod = 'Monthly'
            WHERE au.AccountId = @SelectedAccountId AND au.UserId = @UserId AND au.IsDeleted = 0
              AND a.Status='active' AND (@OwnerOnly=0 OR a.OwnerUserId=@UserId)
            ORDER BY a.Id{d.Limit("1")};",
            new { UserId = userId, SelectedAccountId = selectedAccountId.Value, OwnerOnly = ownerOnly }, cancellationToken: cancellationToken));

        if (overview == null || !overview.AccountId.HasValue)
            return overview;

        var planFeatures = (await connection.QueryAsync<BillingFeatureDto>(new CommandDefinition(@"
            SELECT pf.FeatureKey, pf.IsEnabled, pf.LimitValue
            FROM dbo.Subscriptions s
            INNER JOIN dbo.PlanFeatures pf ON pf.PlanId = s.PlanId
            WHERE s.AccountId = @AccountId AND s.Status IN ('active', 'trialing')
            ORDER BY pf.FeatureKey;",
            new { AccountId = overview.AccountId.Value }, cancellationToken: cancellationToken))).ToList();
        var enabledFeatures = planFeatures.Where(feature => feature.IsEnabled).ToList();

        var usage = new List<BillingUsageDto>();
        foreach (var metric in OverviewUsageMetrics)
        {
            usage.Add(new BillingUsageDto
            {
                MetricKey = metric,
                UsedValue = await CountUsageAsync(overview.AccountId.Value, metric, cancellationToken),
                LimitValue = planFeatures.FirstOrDefault(feature => string.Equals(feature.FeatureKey, metric, StringComparison.OrdinalIgnoreCase))?.LimitValue
            });
        }

        overview.Features = enabledFeatures;
        overview.Usage = usage;
        if (ownerOnly)
        {
            overview.AvailablePlans = await GetActivePlansAsync(overview.Currency, cancellationToken);
            overview.PaymentHistory = await GetRecentPaymentsAsync(overview.AccountId.Value, cancellationToken);
        }
        return overview;
    }

    public async Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (_httpContext?.HttpContext?.Items[AccountScopeSelection.ItemKey] is int selected)
            return selected;
        await using var connection = _database.CreateConnection();
        var accounts = (await connection.QueryAsync<int>(new CommandDefinition(@"
            SELECT DISTINCT AccountId FROM dbo.AccountUsers WHERE UserId=@UserId AND IsDeleted=0",
            new { UserId = userId }, cancellationToken: cancellationToken))).ToArray();
        return accounts.Length == 1 ? accounts[0] : null;
    }

    public async Task<int?> GetAccountIdForProductAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT AccountId
            FROM dbo.Products
            WHERE ID = @ProductId AND Deleted_At IS NULL;",
            new { ProductId = productId }, cancellationToken: cancellationToken));
    }

    public async Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await BillingPlanQueries.GetPlanByCodeAsync(connection, planCode, currency, cancellationToken);
    }

    public async Task<IReadOnlyCollection<BillingPlanSummaryDto>> GetActivePlansAsync(string? currency = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await BillingPlanQueries.GetActivePlansAsync(connection, currency, cancellationToken);
    }

    public async Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await BillingPlanQueries.GetAccountCurrencyAsync(connection, accountId, cancellationToken);
    }

    private async Task<IReadOnlyCollection<BillingPaymentHistoryDto>> GetRecentPaymentsAsync(int accountId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        var payments = await connection.QueryAsync<BillingPaymentHistoryDto>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("@Take")}
                Id,
                PaymentDate,
                PlanName,
                BillingPeriod,
                Amount,
                Currency,
                Status,
                InvoiceId,
                InvoiceAvailable,
                InvoiceUrl
            FROM dbo.BillingPayments
            WHERE AccountId = @AccountId
            ORDER BY PaymentDate DESC, Id DESC{_database.Dialect.Limit("@Take")};",
            new { AccountId = accountId, Take = RecentPaymentCount }, cancellationToken: cancellationToken));

        return payments.ToArray();
    }

    public async Task<int?> GetPlanLimitAsync(int accountId, string metricKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("1")} pf.LimitValue
            FROM dbo.Subscriptions s
            INNER JOIN dbo.PlanFeatures pf ON pf.PlanId = s.PlanId
            WHERE s.AccountId = @AccountId
              AND s.Status IN ('active', 'trialing')
              AND pf.IsEnabled = 1
              AND pf.FeatureKey = @MetricKey{_database.Dialect.Limit("1")};",
            new { AccountId = accountId, MetricKey = metricKey }, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsPlanFeatureEnabledAsync(int accountId, string featureKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.Subscriptions s
                INNER JOIN dbo.PlanFeatures pf ON pf.PlanId = s.PlanId
                WHERE s.AccountId = @AccountId
                  AND s.Status IN ('active', 'trialing')
                  AND pf.FeatureKey = @FeatureKey
                  AND pf.IsEnabled = 1
            ) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END;",
            new { AccountId = accountId, FeatureKey = featureKey }, cancellationToken: cancellationToken));
    }

    public async Task<int> CountUsageAsync(int accountId, string metricKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var sql = metricKey switch
        {
            "MaxProducts" => "SELECT COUNT(1) FROM dbo.Products WHERE AccountId = @AccountId AND Deleted_At IS NULL",
            "MaxUsers" => "SELECT COUNT(1) FROM dbo.AccountUsers WHERE AccountId = @AccountId AND IsDeleted = 0",
            "MaxDepartments" => @"
                SELECT COUNT(1)
                FROM dbo.Departments d
                INNER JOIN dbo.Products p ON p.ID = d.Product_ID
                WHERE p.AccountId = @AccountId AND p.Deleted_At IS NULL
                  AND d.Is_Deleted = 0",
            "StorageMb" => $@"
                SELECT CAST(CEILING(COALESCE(SUM(CAST(f.File_Size AS DECIMAL(18,2))), 0) / 1048576.0) AS INT)
                FROM dbo.CDN_Files f
                INNER JOIN dbo.Products p ON p.ID = f.Product_ID
                WHERE p.AccountId = @AccountId
                  AND {StorageUsageSql.CountedFilePredicate(_database.Dialect)}",
            _ => "SELECT 0"
        };

        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { AccountId = accountId }, cancellationToken: cancellationToken));
    }

    public async Task<int> CountEnterpriseUsageAsync(string metricKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var sql = metricKey switch
        {
            "MaxProducts" => "SELECT COUNT(1) FROM dbo.Products WHERE Deleted_At IS NULL",
            "MaxUsers" => @"
                SELECT COUNT(DISTINCT pu.User_ID)
                FROM dbo.Product_Users pu
                INNER JOIN dbo.Products p ON p.ID = pu.Product_ID AND p.Deleted_At IS NULL",
            "MaxDepartments" => @"
                SELECT COUNT(1)
                FROM dbo.Departments d
                INNER JOIN dbo.Products p ON p.ID = d.Product_ID AND p.Deleted_At IS NULL
                WHERE d.Is_Deleted = 0",
            "StorageMb" => $@"
                SELECT CAST(CEILING(COALESCE(SUM(CAST(f.File_Size AS DECIMAL(18,2))), 0) / 1048576.0) AS INT)
                FROM dbo.CDN_Files f
                LEFT JOIN dbo.Products p ON p.ID = f.Product_ID
                WHERE {StorageUsageSql.CountedFilePredicate(_database.Dialect)}",
            _ => "SELECT 0"
        };

        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await AccountBillingOwnership.CanManageAsync(connection, accountId, userId, cancellationToken);
    }

    public async Task<bool> ChangeAccountPlanAsync(int accountId, string planCode, int changedByUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        var planId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT Id
            FROM dbo.Plans
            WHERE Code = @PlanCode AND IsActive = 1;",
            new { PlanCode = planCode }, cancellationToken: cancellationToken));

        if (!planId.HasValue)
            return false;

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            var subscriptionId = await ReplaceActiveSubscriptionAsync(connection, transaction, accountId, planId.Value, cancellationToken);

            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.SubscriptionEvents (SubscriptionId, AccountId, EventType, PayloadJson)
                VALUES (@SubscriptionId, @AccountId, 'plan_changed', @PayloadJson);",
                new
                {
                    SubscriptionId = subscriptionId,
                    AccountId = accountId,
                    PayloadJson = $"{{\"planCode\":\"{planCode}\",\"changedByUserId\":{changedByUserId}}}"
                }, transaction, cancellationToken: cancellationToken));

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static async Task<int> ReplaceActiveSubscriptionAsync(DbConnection connection, DbTransaction transaction, int accountId, int planId, CancellationToken cancellationToken)
    {
        // The account row serializes plan changes, so that a parallel one cannot leave a second active subscription.
        var d = connection.Dialect();
        await connection.ExecuteAsync(new CommandDefinition(
            $"SELECT Id FROM dbo.Accounts{d.Hint("UPDLOCK,HOLDLOCK")}WHERE Id = @AccountId{d.ForUpdate()};",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Subscriptions
            SET Status = 'changed', CurrentPeriodEnd = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
            WHERE AccountId = @AccountId AND Status IN ('active', 'trialing');",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));

        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status, CurrentPeriodStart)
            VALUES (@AccountId, @PlanId, 'active', SYSUTCDATETIME()){d.ReturnIdentity()}",
            new { AccountId = accountId, PlanId = planId }, transaction, cancellationToken: cancellationToken));
    }
}
