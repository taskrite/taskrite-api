using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class BillingTests(TestDatabase test)
{
    private readonly BillingRepository _billing = new(test.Configuration);

    [Fact]
    public async Task Overview_shows_plan_usage_and_payments_of_the_account()
    {
        var product = await test.Data.ProductAsync();
        await test.Data.ExecuteAsync("INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status) VALUES (@AccountId, 2, 'active')", new { product.AccountId });
        await test.Data.ExecuteAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, 'Support')", new { product.Id });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.CDN_Files (Product_ID, Uploaded_By, Original_Name, Stored_Name, File_Path, File_Size) VALUES (@Id, @OwnerUserId, 'a', 'a', 'a', 1100000)
            """, new { product.Id, product.OwnerUserId });
        for (var day = 1; day <= 6; day++)
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.BillingPayments (AccountId, PaymentDate, PlanName, Amount, Currency, Status)
                VALUES (@AccountId, @date, 'Premium', @day, 'TRY', 'paid')
                """,
                new { product.AccountId, date = new DateTime(2026, 1, day), day });

        var overview = (await _billing.GetCurrentOverviewAsync(product.OwnerUserId))!;
        Assert.Equal((product.AccountId, "premium", "active", "TRY", 199m, "Monthly"),
            (overview.AccountId, overview.PlanCode, overview.SubscriptionStatus, overview.Currency, overview.PriceMonthlyDecimal, overview.BillingPeriod));
        var features = overview.Features.Select(feature => feature.FeatureKey).ToArray();
        Assert.Contains("Webhook", features);
        Assert.DoesNotContain("Api_Tester", features);
        Assert.Equal([("MaxProducts", 1, 10), ("MaxUsers", 1, 15), ("MaxDepartments", 1, 20), ("StorageMb", 2, 10240)],
            overview.Usage.Select(usage => (usage.MetricKey, usage.UsedValue, usage.LimitValue ?? 0)));
        Assert.Equal([6m, 5m, 4m, 3m, 2m], overview.PaymentHistory.Select(payment => payment.Amount));
        Assert.Equal(["free", "premium"], overview.AvailablePlans.Select(plan => plan.Code).Where(code => code is "free" or "premium"));

        var member = await test.Data.UserAsync();
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @member, 'member')", new { product.AccountId, member });
        Assert.Null(await _billing.GetCurrentOverviewAsync(member));
        Assert.Empty((await _billing.GetCurrentEntitlementsAsync(member))!.PaymentHistory);

        Assert.Equal(20, await _billing.GetPlanLimitAsync(product.AccountId, "MaxDepartments"));
        Assert.Null(await _billing.GetPlanLimitAsync(product.AccountId, "Core"));
        Assert.True(await _billing.IsPlanFeatureEnabledAsync(product.AccountId, "webhook"));
        Assert.False(await _billing.IsPlanFeatureEnabledAsync(product.AccountId, "Api_Tester"));
        Assert.Equal(product.AccountId, await _billing.GetAccountIdForProductAsync(product.Id));
        Assert.True(await _billing.IsAccountBillingAdminAsync(product.AccountId, product.OwnerUserId));
        Assert.False(await _billing.IsAccountBillingAdminAsync(product.AccountId, member));
        Assert.Equal(0, await _billing.CountUsageAsync(product.AccountId, "Unknown"));
        foreach (var metric in new[] { "MaxProducts", "MaxUsers", "MaxDepartments", "StorageMb" })
            Assert.True(await _billing.CountEnterpriseUsageAsync(metric) > 0, metric);
        Assert.Equal(0, await _billing.CountEnterpriseUsageAsync("Unknown"));
    }

    [Fact]
    public async Task Plans_have_the_price_of_the_requested_currency_or_their_own()
    {
        Assert.Equal((199m, "TRY"), Price(await _billing.GetPlanByCodeAsync("PREMIUM", "TRY")));
        Assert.Equal((5m, "USD"), Price(await _billing.GetPlanByCodeAsync("premium", "USD")));
        Assert.Null(await _billing.GetPlanByCodeAsync("missing", "TRY"));
        var plans = await _billing.GetActivePlansAsync("USD");
        Assert.Equal(plans.Select(plan => plan.PriceMonthlyDecimal).Order(), plans.Select(plan => plan.PriceMonthlyDecimal));

        var product = await test.Data.ProductAsync();
        Assert.Equal("TRY", await _billing.GetAccountBillingCurrencyAsync(product.AccountId));
        await test.Data.ExecuteAsync("UPDATE dbo.Accounts SET BillingCurrency = 'USD' WHERE Id = @AccountId", new { product.AccountId });
        Assert.Equal("USD", await _billing.GetAccountBillingCurrencyAsync(product.AccountId));

        static (decimal, string) Price(BillingPlanSummaryDto? plan) => (plan!.PriceMonthlyDecimal, plan.Currency);
    }

    [Fact]
    public async Task Parallel_plan_changes_leave_one_active_subscription()
    {
        var product = await test.Data.ProductAsync();
        Assert.False(await _billing.ChangeAccountPlanAsync(product.AccountId, "missing", product.OwnerUserId));
        var changes = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => _billing.ChangeAccountPlanAsync(
            product.AccountId,
            index % 2 == 0 ? "free" : "premium",
            product.OwnerUserId)));
        Assert.All(changes, Assert.True);
        Assert.Equal(1, await ActiveSubscriptionsAsync(product.AccountId));
        Assert.Equal(8, await test.Data.ScalarAsync<int>("""
            SELECT COUNT(DISTINCT SubscriptionId)
            FROM dbo.SubscriptionEvents
            WHERE AccountId = @AccountId AND EventType = 'plan_changed'
            """, new { product.AccountId }));
    }

    [Fact]
    public async Task Repeated_and_parallel_callbacks_pay_an_order_once()
    {
        var product = await test.Data.ProductAsync();
        var order = await OrderAsync(product.AccountId);
        var callback = Callback(order);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _billing.CompleteOrderPaymentAsync(callback)));
        Assert.Single(results, result => result.Outcome == BillingPaymentCompletionOutcome.Applied);
        Assert.Equal(5, results.Count(result => result.Outcome == BillingPaymentCompletionOutcome.Duplicate));
        Assert.Equal(("premium", "Premium", 199m, "TRY", "Monthly"), (results[0].PlanCode, results[0].PlanName, results[0].Amount, results[0].Currency, results[0].BillingPeriod));
        Assert.Equal("paid", await test.Data.ScalarAsync<string>("SELECT Status FROM dbo.Orders WHERE Id = @order", new { order }));
        Assert.Equal(1, await ActiveSubscriptionsAsync(product.AccountId));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.BillingPayments WHERE AccountId = @AccountId", new { product.AccountId }));

        // Another event for the paid order, then the first event for another order.
        callback.ProviderEventId = TestData.Unique("event");
        Assert.Equal(BillingPaymentCompletionOutcome.Duplicate, (await _billing.CompleteOrderPaymentAsync(callback)).Outcome);
        var second = Callback(await OrderAsync(product.AccountId));
        second.ProviderEventId = callback.ProviderEventId;
        Assert.Equal(BillingPaymentCompletionOutcome.ProviderMismatch, (await _billing.CompleteOrderPaymentAsync(second)).Outcome);
        Assert.Equal("pending_payment", await test.Data.ScalarAsync<string>("SELECT Status FROM dbo.Orders WHERE Id = @OrderId", new { second.OrderId }));

        // One payment of the provider cannot pay two orders.
        second.ProviderEventId = TestData.Unique("event");
        second.ProviderReference = callback.ProviderReference;
        Assert.True((await Assert.ThrowsAnyAsync<DbException>(() => _billing.CompleteOrderPaymentAsync(second))).IsUniqueViolation());
        Assert.Equal("pending_payment", await test.Data.ScalarAsync<string>("SELECT Status FROM dbo.Orders WHERE Id = @OrderId", new { second.OrderId }));
    }

    [Fact]
    public async Task Callback_that_does_not_fit_the_order_is_refused()
    {
        var product = await test.Data.ProductAsync();
        var order = await OrderAsync(product.AccountId);
        async Task<BillingPaymentCompletionOutcome> OutcomeAsync(Action<BillingPaymentCallbackCommand> change)
        {
            var callback = Callback(order);
            change(callback);
            return (await _billing.CompleteOrderPaymentAsync(callback)).Outcome;
        }

        Assert.Equal(BillingPaymentCompletionOutcome.UnknownOrder, await OutcomeAsync(callback => callback.OrderId = Guid.NewGuid()));
        Assert.Equal(BillingPaymentCompletionOutcome.UnknownOrder, await OutcomeAsync(callback => (callback.OrderId, callback.OrderNumber) = (null, null)));
        Assert.Equal(BillingPaymentCompletionOutcome.AmountMismatch, await OutcomeAsync(callback => callback.Amount = 1));
        Assert.Equal(BillingPaymentCompletionOutcome.CurrencyMismatch, await OutcomeAsync(callback => callback.Currency = "USD"));
        Assert.Equal(BillingPaymentCompletionOutcome.ProviderMismatch, await OutcomeAsync(callback => callback.Provider = "other"));
        var number = await test.Data.ScalarAsync<string>("SELECT OrderNumber FROM dbo.Orders WHERE Id = @order", new { order });
        Assert.Equal(BillingPaymentCompletionOutcome.Applied, await OutcomeAsync(callback => (callback.OrderId, callback.OrderNumber) = (null, number)));
    }

    [Fact]
    public async Task A_user_creates_one_company_even_with_parallel_requests()
    {
        var companies = new WorkspaceAccountRepository(test.ConfigurationWith(("Deployment:Mode", "SaaS")));
        var user = await test.Data.UserAsync();
        Assert.True((await companies.GetAsync(user)).CanCreateCompany);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => companies.CreateAsync(user, "Işık A.Ş.")));
        var created = Assert.Single(results, result => result.Succeeded).Value!;
        var accounts = await companies.GetAsync(user);
        Assert.False(accounts.CanCreateCompany);
        Assert.Equal(created, Assert.Single(accounts.Accounts));
        Assert.Equal(("Işık A.Ş.", "owner", true), (created.Name, created.Role, created.IsOwner));
        Assert.Equal(3, await _billing.GetPlanLimitAsync(created.Id, "MaxProducts"));
    }

    [Fact]
    public async Task Installation_account_is_created_once_and_adopts_products_with_their_files()
    {
        // Other tests may have created the account already.
        await test.Data.ExecuteAsync("UPDATE dbo.Accounts SET DeploymentType = 'Former' WHERE DeploymentType = 'Installation'");
        var product = await test.Data.ProductAsync();
        var owned = await test.Data.ProductAsync();
        async Task<int> EnsureAsync()
        {
            await using var connection = await test.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var id = await InstallationAccount.EnsureAsync(connection, transaction, product.OwnerUserId, default);
            await transaction.CommitAsync();
            return id;
        }
        var installation = Assert.Single((await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => EnsureAsync()))).Distinct());
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Accounts WHERE DeploymentType = 'Installation'"));

        await test.Data.ExecuteAsync("UPDATE dbo.Products SET AccountId = NULL WHERE ID = @Id", new { product.Id });
        foreach (var productId in new[] { product.Id, owned.Id })
        {
            await test.Data.ExecuteAsync("""
                INSERT INTO dbo.CdnObjectDeletionJobs (JobId, FileId, ProductId, Module, StorageProvider, BucketName, ObjectReference)
                VALUES (@id, 1, @productId, 'm', 'R2', 'b', @reference);
                INSERT INTO dbo.CdnObjectDeletionLegalHolds (HoldId, ProductId, ObjectReference, ReasonReference, CreatedBy) VALUES (@id, @productId, @reference, 'r', 1);
                """, new { id = Guid.NewGuid(), productId, reference = TestData.Unique("object") });
        }
        await using var connection = await test.OpenAsync();
        Assert.True(await InstallationAccount.AdoptProductsAsync(connection, default) >= 1);
        Assert.Equal(0, await InstallationAccount.AdoptProductsAsync(connection, default));
        foreach (var table in new[] { "CdnObjectDeletionJobs", "CdnObjectDeletionLegalHolds" })
        {
            Assert.Equal(installation, await test.Data.ScalarAsync<int?>($"SELECT AccountId FROM dbo.{table} WHERE ProductId = @Id", new { product.Id }));
            Assert.Null(await test.Data.ScalarAsync<int?>($"SELECT AccountId FROM dbo.{table} WHERE ProductId = @Id", new { owned.Id }));
        }
        Assert.Equal(installation, await _billing.GetAccountIdForProductAsync(product.Id));
        Assert.Equal(owned.AccountId, await _billing.GetAccountIdForProductAsync(owned.Id));

        var outsider = await test.Data.UserAsync();
        var member = $"SELECT CAST(CASE WHEN {InstallationAccount.MemberPredicate("@account")} THEN 1 ELSE 0 END AS bit)";
        Assert.True(await connection.ExecuteScalarAsync<bool>(member, new { account = installation, UserId = outsider }));
        Assert.False(await connection.ExecuteScalarAsync<bool>(member, new { account = owned.AccountId, UserId = outsider }));
    }

    [Theory]
    [InlineData("GET", "/api/billing/overview", true, 200)]
    [InlineData("GET", "/api/billing/overview", false, 403)]
    [InlineData("POST", "/api/products", true, 200)]
    [InlineData("POST", "/api/products", false, 403)]
    [InlineData("GET", "/api/account-entitlements/current", false, 200)]
    public async Task Request_uses_the_account_its_user_belongs_to(string method, string path, bool owner, int status)
    {
        var product = await test.Data.ProductAsync();
        var member = await test.Data.UserAsync();
        await test.Data.ExecuteAsync("INSERT INTO dbo.AccountUsers (AccountId, UserId, Role) VALUES (@AccountId, @member, 'member')", new { product.AccountId, member });
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, (owner ? product.OwnerUserId : member).ToString())], "test"))
        };
        context.Request.Method = method;
        context.Request.Path = path;
        await new AccountScopeMiddleware(_ => Task.CompletedTask).InvokeAsync(context, test.ConfigurationWith(("Deployment:Mode", "SaaS")));
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(product.AccountId, context.Items[AccountScopeSelection.ItemKey]);
    }

    [Fact]
    public async Task Server_errors_are_recorded_for_administrators()
    {
        var trace = TestData.Unique("trace");
        await new AdminErrorEventStore(test.Configuration, NullLogger.Instance).TryWriteAsync(new("API", "/api/tasks", "GET", 500, new string('m', 2000), trace));
        Assert.Equal(1024, await test.Data.ScalarAsync<int>("SELECT LEN(Message) FROM dbo.System_Admin_ErrorEvents WHERE TraceId = @trace AND StatusCode = 500", new { trace }));
    }

    private Task<int> ActiveSubscriptionsAsync(int accountId)
        => test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Subscriptions WHERE AccountId = @accountId AND Status = 'active'", new { accountId });

    private async Task<Guid> OrderAsync(int accountId)
    {
        var id = Guid.NewGuid();
        var profile = await test.Data.InsertAsync("""
            INSERT INTO dbo.BillingProfiles (AccountId, ProfileName, BillingType, Email, CountryCode, City, AddressLine1)
            VALUES (@accountId, 'p', 'individual', 'e', 'TR', 'c', 'a')
            """, new { accountId });
        await test.Data.ExecuteAsync("""
            INSERT INTO dbo.Orders (Id, AccountId, OrderNumber, Status, Currency, Subtotal, DiscountTotal, TaxTotal, GrandTotal, BillingProfileId, ProviderCode, IdempotencyKey)
            VALUES (@id, @accountId, @number, 'pending_payment', 'TRY', 199, 0, 0, 199, @profile, 'test', @number);
            INSERT INTO dbo.OrderItems (OrderId, ItemName, PlanId, PlanCode, BillingInterval, Quantity, UnitPrice, Subtotal, TaxTotal, Total)
            VALUES (@id, 'Premium', 2, '', 'monthly', 1, 199, 199, 0, 199), (@id, 'Extra', 1, 'free', 'yearly', 1, 0, 0, 0, 0);
            """, new { id, accountId, profile, number = TestData.Unique("TR") });
        return id;
    }

    private static BillingPaymentCallbackCommand Callback(Guid order) => new()
    {
        OrderId = order,
        Provider = "test",
        ProviderEventId = TestData.Unique("event"),
        ProviderReference = "ref-" + order,
        Amount = 199,
        Currency = "TRY"
    };
}
