using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Checkout;

public sealed class CheckoutRepository : ICheckoutRepository
{
    private const string ProfileColumns = @"Id, ProfileName, BillingType, BusinessEntityType, FirstName, LastName, CompanyName, TaxOffice,
                   TaxNumberType, TaxNumberLast4, Email, Phone, CountryCode, City, District, AddressLine1, AddressLine2, PostalCode, IsDefault";
    private const string PaymentProviderColumns = "Code, DisplayName, Description, IsEnabled, IsConfigured, SupportedCurrencies, SupportedPaymentMethods, SortOrder";

    // A missing date comes last on both databases.
    private const string NewestCartFirst = "CASE WHEN UpdatedAt IS NULL THEN 1 ELSE 0 END, UpdatedAt DESC, CreatedAt DESC";

    private readonly TaskRiteDatabase _database;
    private readonly IHttpContextAccessor? _httpContext;

    public CheckoutRepository(IConfiguration configuration, IHttpContextAccessor? httpContext = null)
    {
        _httpContext = httpContext;
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<int?> GetAccountIdForUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (_httpContext?.HttpContext?.Items[AccountScopeSelection.ItemKey] is int selected)
            return selected;
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("1")} AccountId
            FROM dbo.AccountUsers
            WHERE UserId = @UserId AND IsDeleted = 0
            ORDER BY CASE WHEN Role = 'owner' THEN 0 ELSE 1 END, AccountId{_database.Dialect.Limit("1")};",
            new { UserId = userId }, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsAccountBillingAdminAsync(int accountId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await AccountBillingOwnership.CanManageAsync(connection, accountId, userId, cancellationToken);
    }

    public async Task<string> GetAccountBillingCurrencyAsync(int accountId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await BillingPlanQueries.GetAccountCurrencyAsync(connection, accountId, cancellationToken);
    }

    public async Task<BillingPlanSummaryDto?> GetPlanByCodeAsync(string planCode, string? currency = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await BillingPlanQueries.GetPlanByCodeAsync(connection, planCode, currency, cancellationToken);
    }

    public async Task<CheckoutCartDto?> GetOpenCartAsync(int accountId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ReadOpenCartAsync(connection, null, accountId, cancellationToken);
    }

    private async Task<CheckoutCartDto?> ReadOpenCartAsync(DbConnection connection, DbTransaction? transaction, int accountId, CancellationToken cancellationToken)
    {
        var cart = await connection.QueryFirstOrDefaultAsync<CheckoutCartDto>(new CommandDefinition($@"
            SELECT {_database.Dialect.Top("1")} Id, Status, Currency, ExpiresAt
            FROM dbo.CheckoutSessions
            WHERE AccountId = @AccountId AND Status = 'open' AND ExpiresAt > SYSUTCDATETIME()
            ORDER BY {NewestCartFirst}{_database.Dialect.Limit("1")};",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
        if (cart == null || !cart.Id.HasValue)
            return cart;
        cart.Items = await GetCartItemsAsync(connection, transaction, cart.Id.Value, cancellationToken);
        return cart;
    }

    public async Task<CheckoutCartDto> UpsertCartItemAsync(int accountId, BillingPlanSummaryDto plan, string billingInterval, int quantity, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // One open cart per account, also when the first two choices arrive together.
            if (!await transaction.LockAsync($"TaskRite:Cart:{accountId}", TimeSpan.FromSeconds(10), cancellationToken))
                throw new TimeoutException("The cart is busy.");
            var cartId = await GetOrCreateCartIdAsync(connection, transaction, accountId, BillingCurrency.Normalize(plan.Currency), cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(@"
                DELETE FROM dbo.CartItems WHERE CartId = @CartId;
                INSERT INTO dbo.CartItems (CartId, PlanId, PlanCode, BillingInterval, Quantity, ApplicableOptions)
                VALUES (@CartId, @PlanId, @PlanCode, @BillingInterval, @Quantity, @ApplicableOptions);
                UPDATE dbo.CheckoutSessions SET UpdatedAt = SYSUTCDATETIME(), Currency = @Currency WHERE Id = @CartId;",
                new
                {
                    CartId = cartId,
                    PlanId = plan.Id,
                    PlanCode = plan.Code,
                    BillingInterval = billingInterval,
                    Quantity = quantity,
                    ApplicableOptions = (string?)null,
                    Currency = BillingCurrency.Normalize(plan.Currency)
                }, transaction, cancellationToken: cancellationToken));
            // Read before the commit: afterwards the next choice may already be changing the cart.
            var cart = (await ReadOpenCartAsync(connection, transaction, accountId, cancellationToken))!;
            await transaction.CommitAsync(cancellationToken);
            return cart;
        }
        catch
        {
            await RollbackIfActiveAsync(transaction, cancellationToken);
            throw;
        }
    }

    public async Task<CheckoutCartDto?> UpdateCartItemAsync(int accountId, long itemId, string? billingInterval, int? quantity, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        // The cart first, like every other change of a cart: PostgreSQL runs both statements as one transaction.
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.CheckoutSessions SET UpdatedAt = SYSUTCDATETIME()
            WHERE AccountId = @AccountId AND Id IN (SELECT CartId FROM dbo.CartItems WHERE Id = @ItemId);
            UPDATE dbo.CartItems
            SET BillingInterval = COALESCE(@BillingInterval, BillingInterval),
                Quantity = COALESCE(@Quantity, Quantity),
                UpdatedAt = SYSUTCDATETIME()
            WHERE Id = @ItemId AND CartId IN (SELECT Id FROM dbo.CheckoutSessions WHERE AccountId = @AccountId AND Status = 'open');",
            new { AccountId = accountId, ItemId = itemId, BillingInterval = billingInterval, Quantity = quantity }, cancellationToken: cancellationToken));
        return await GetOpenCartAsync(accountId, cancellationToken);
    }

    public async Task<CheckoutCartDto?> DeleteCartItemAsync(int accountId, long itemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            DELETE FROM dbo.CartItems
            WHERE Id = @ItemId AND CartId IN (SELECT Id FROM dbo.CheckoutSessions WHERE AccountId = @AccountId AND Status = 'open');",
            new { AccountId = accountId, ItemId = itemId }, cancellationToken: cancellationToken));
        return await GetOpenCartAsync(accountId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<BillingProfileDto>> GetBillingProfilesAsync(int accountId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var rows = await connection.QueryAsync<BillingProfileDto>(new CommandDefinition($@"
            SELECT {ProfileColumns}
            FROM dbo.BillingProfiles
            WHERE AccountId = @AccountId AND IsDeleted = 0
            ORDER BY IsDefault DESC, CreatedAt DESC;",
            new { AccountId = accountId }, cancellationToken: cancellationToken));
        return rows.Select(MaskProfile).ToArray();
    }

    public async Task<BillingProfileDto?> GetBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<BillingProfileDto>(new CommandDefinition($@"
            SELECT {ProfileColumns}
            FROM dbo.BillingProfiles
            WHERE AccountId = @AccountId AND Id = @Id AND IsDeleted = 0;",
            new { AccountId = accountId, Id = id }, cancellationToken: cancellationToken));
        return row == null ? null : MaskProfile(row);
    }

    public async Task<BillingProfileDto> CreateBillingProfileAsync(int accountId, BillingProfileRequestDto request, ProtectedTaxIdentifier? protectedTaxIdentifier, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockProfilesAsync(transaction, accountId, cancellationToken);
            if (request.IsDefault == true)
            {
                await ClearDefaultsAsync(connection, transaction, accountId, cancellationToken);
            }

            var id = await connection.ExecuteScalarAsync<long>(new CommandDefinition($@"
                INSERT INTO dbo.BillingProfiles
                    (AccountId, ProfileName, BillingType, BusinessEntityType, FirstName, LastName, CompanyName, TaxOffice, TaxNumberType,
                     TaxNumberEncrypted, TaxNumberNonce, TaxNumberAuthTag, TaxNumberLookupHash, TaxNumberLast4, EncryptionKeyId,
                     Email, Phone, CountryCode, City, District, AddressLine1, AddressLine2, PostalCode, IsDefault)
                {_database.Dialect.Output("INSERTED.Id")}
                VALUES
                    (@AccountId, @ProfileName, @BillingType, @BusinessEntityType, @FirstName, @LastName, @CompanyName, @TaxOffice, @TaxNumberType,
                     @TaxNumberEncrypted, @TaxNumberNonce, @TaxNumberAuthTag, @TaxNumberLookupHash, @TaxNumberLast4, @EncryptionKeyId,
                     @Email, @Phone, @CountryCode, @City, @District, @AddressLine1, @AddressLine2, @PostalCode, @IsDefault){_database.Dialect.Returning("Id")};",
                BuildProfileParams(accountId, request, protectedTaxIdentifier), transaction, cancellationToken: cancellationToken));

            await EnsureDefaultIfOnlyProfileAsync(connection, transaction, accountId, id, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (await GetBillingProfileAsync(accountId, id, cancellationToken))!;
        }
        catch
        {
            await RollbackIfActiveAsync(transaction, cancellationToken);
            throw;
        }
    }

    public async Task<BillingProfileDto?> UpdateBillingProfileAsync(int accountId, long id, BillingProfileRequestDto request, ProtectedTaxIdentifier? protectedTaxIdentifier, bool replaceTaxNumber, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockProfilesAsync(transaction, accountId, cancellationToken);
            if (request.IsDefault == true)
                await ClearDefaultsAsync(connection, transaction, accountId, cancellationToken);
            var affected = await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.BillingProfiles
                SET ProfileName = @ProfileName,
                    BillingType = @BillingType,
                    BusinessEntityType = @BusinessEntityType,
                    FirstName = @FirstName,
                    LastName = @LastName,
                    CompanyName = @CompanyName,
                    TaxOffice = @TaxOffice,
                    TaxNumberType = COALESCE(@TaxNumberType, TaxNumberType),
                    {(replaceTaxNumber ? "TaxNumberEncrypted = @TaxNumberEncrypted, TaxNumberNonce = @TaxNumberNonce, TaxNumberAuthTag = @TaxNumberAuthTag, TaxNumberLookupHash = @TaxNumberLookupHash, TaxNumberLast4 = @TaxNumberLast4, EncryptionKeyId = @EncryptionKeyId," : string.Empty)}
                    Email = @Email,
                    Phone = @Phone,
                    CountryCode = @CountryCode,
                    City = @City,
                    District = @District,
                    AddressLine1 = @AddressLine1,
                    AddressLine2 = @AddressLine2,
                    PostalCode = @PostalCode,
                    IsDefault = CASE WHEN @IsDefault = 1 THEN 1 ELSE IsDefault END,
                    UpdatedAt = SYSUTCDATETIME()
                WHERE AccountId = @AccountId AND Id = @Id AND IsDeleted = 0;",
                BuildProfileParams(accountId, request, protectedTaxIdentifier, id), transaction, cancellationToken: cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            return affected == 0 ? null : await GetBillingProfileAsync(accountId, id, cancellationToken);
        }
        catch
        {
            await RollbackIfActiveAsync(transaction, cancellationToken);
            throw;
        }
    }

    public async Task<bool> DeleteBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockProfilesAsync(transaction, accountId, cancellationToken);
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.BillingProfiles
            SET IsDeleted = 1, DeletedAt = SYSUTCDATETIME(), IsDefault = 0, UpdatedAt = SYSUTCDATETIME()
            WHERE AccountId = @AccountId AND Id = @Id AND IsDeleted = 0;",
            new { AccountId = accountId, Id = id }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.BillingProfiles
            SET IsDefault = 1, UpdatedAt = SYSUTCDATETIME()
            WHERE Id = (SELECT {_database.Dialect.Top("1")} Id FROM dbo.BillingProfiles WHERE AccountId = @AccountId AND IsDeleted = 0 ORDER BY CreatedAt DESC{_database.Dialect.Limit("1")})
              AND NOT EXISTS (SELECT 1 FROM dbo.BillingProfiles WHERE AccountId = @AccountId AND IsDefault = 1 AND IsDeleted = 0);",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return affected > 0;
    }

    public async Task<bool> SetDefaultBillingProfileAsync(int accountId, long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockProfilesAsync(transaction, accountId, cancellationToken);
            var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
                SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.BillingProfiles WHERE AccountId = @AccountId AND Id = @Id AND IsDeleted = 0) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END;",
                new { AccountId = accountId, Id = id }, transaction, cancellationToken: cancellationToken));
            if (!exists)
            {
                await RollbackIfActiveAsync(transaction, cancellationToken);
                return false;
            }
            await ClearDefaultsAsync(connection, transaction, accountId, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.BillingProfiles SET IsDefault = 1, UpdatedAt = SYSUTCDATETIME() WHERE AccountId = @AccountId AND Id = @Id;",
                new { AccountId = accountId, Id = id }, transaction, cancellationToken: cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await RollbackIfActiveAsync(transaction, cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyCollection<PaymentProviderDto>> GetPaymentProvidersAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var rows = await connection.QueryAsync<PaymentProviderRow>(new CommandDefinition($@"
            SELECT {PaymentProviderColumns}
            FROM dbo.PaymentProviders
            ORDER BY SortOrder, DisplayName;",
            cancellationToken: cancellationToken));
        return rows.Select(ToPaymentProvider).ToArray();
    }

    public async Task<PaymentProviderDto?> GetPaymentProviderAsync(string providerCode, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<PaymentProviderRow>(new CommandDefinition($@"
            SELECT {PaymentProviderColumns}
            FROM dbo.PaymentProviders
            WHERE Code = @ProviderCode;",
            new { ProviderCode = providerCode }, cancellationToken: cancellationToken));
        return row == null ? null : ToPaymentProvider(row);
    }

    public async Task<CheckoutOrderDto?> GetOrderByIdempotencyKeyAsync(int accountId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<CheckoutOrderDto>(new CommandDefinition(@"
            SELECT Id, OrderNumber, Status, Currency, GrandTotal
            FROM dbo.Orders
            WHERE AccountId = @AccountId AND IdempotencyKey = @IdempotencyKey;",
            new { AccountId = accountId, IdempotencyKey = idempotencyKey }, cancellationToken: cancellationToken));
    }

    public async Task<CheckoutOrderDto?> CreateOrderAsync(int accountId, CheckoutCartDto cart, CheckoutQuoteDto quote, BillingProfileDto billingProfile, string providerCode, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // First of all, so that a second order of the same cart waits here and then finds it closed.
            var closed = await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.CheckoutSessions SET Status = 'ordered', UpdatedAt = SYSUTCDATETIME() WHERE Id = @CartId AND AccountId = @AccountId AND Status = 'open';",
                new { CartId = cart.Id, AccountId = accountId }, transaction, cancellationToken: cancellationToken));
            if (closed == 0)
            {
                await RollbackIfActiveAsync(transaction, cancellationToken);
                return null;
            }

            var orderId = Guid.NewGuid();
            var orderNumber = $"TR-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100000, 999999)}";
            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO dbo.Orders
                    (Id, AccountId, CartId, OrderNumber, Status, Currency, Subtotal, DiscountTotal, TaxTotal, GrandTotal, BillingProfileId, ProviderCode, IdempotencyKey)
                VALUES
                    (@Id, @AccountId, @CartId, @OrderNumber, 'pending_payment', @Currency, @Subtotal, @DiscountTotal, @TaxTotal, @GrandTotal, @BillingProfileId, @ProviderCode, @IdempotencyKey);",
                new
                {
                    Id = orderId,
                    AccountId = accountId,
                    CartId = cart.Id,
                    OrderNumber = orderNumber,
                    Currency = quote.Currency,
                    Subtotal = quote.Subtotal,
                    DiscountTotal = quote.DiscountTotal,
                    TaxTotal = quote.TaxTotal,
                    GrandTotal = quote.GrandTotal,
                    BillingProfileId = billingProfile.Id,
                    ProviderCode = providerCode,
                    IdempotencyKey = idempotencyKey
                }, transaction, cancellationToken: cancellationToken));

            foreach (var line in quote.Lines)
            {
                await connection.ExecuteAsync(new CommandDefinition(@"
                    INSERT INTO dbo.OrderItems (OrderId, ItemName, PlanId, PlanCode, BillingInterval, Quantity, UnitPrice, Subtotal, TaxTotal, Total, SnapshotJson)
                    VALUES (@OrderId, @ItemName, @PlanId, @PlanCode, @BillingInterval, @Quantity, @UnitPrice, @Subtotal, @TaxTotal, @Total, @SnapshotJson);",
                    new
                    {
                        OrderId = orderId,
                        ItemName = line.Label,
                        PlanId = line.PlanId,
                        PlanCode = line.PlanCode,
                        BillingInterval = "monthly",
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        Subtotal = line.Subtotal,
                        TaxTotal = line.TaxTotal,
                        Total = line.Total,
                        SnapshotJson = JsonSerializer.Serialize(line)
                    }, transaction, cancellationToken: cancellationToken));
            }

            await SnapshotBillingProfileAsync(connection, transaction, orderId, accountId, billingProfile, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new CheckoutOrderDto { Id = orderId, OrderNumber = orderNumber, Status = "pending_payment", Currency = quote.Currency, GrandTotal = quote.GrandTotal };
        }
        catch
        {
            await RollbackIfActiveAsync(transaction, cancellationToken);
            throw;
        }
    }

    /// <summary>Copies the invoice details onto the order; the encrypted tax number is copied inside SQL.</summary>
    private static async Task SnapshotBillingProfileAsync(DbConnection connection, DbTransaction transaction, Guid orderId, int accountId, BillingProfileDto billingProfile, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.OrderBillingSnapshots
                (OrderId, BillingType, BusinessEntityType, RecipientName, TaxOffice, TaxNumberType, TaxNumberEncrypted, TaxNumberNonce, TaxNumberAuthTag, TaxNumberLookupHash, TaxNumberLast4, EncryptionKeyId,
                 Email, Phone, CountryCode, City, District, AddressLine1, AddressLine2, PostalCode)
            SELECT
                @OrderId, @BillingType, @BusinessEntityType, @RecipientName, @TaxOffice, @TaxNumberType, bp.TaxNumberEncrypted, bp.TaxNumberNonce, bp.TaxNumberAuthTag, bp.TaxNumberLookupHash, bp.TaxNumberLast4, bp.EncryptionKeyId,
                @Email, @Phone, @CountryCode, @City, @District, @AddressLine1, @AddressLine2, @PostalCode
            FROM dbo.BillingProfiles bp
            WHERE bp.AccountId = @AccountId AND bp.Id = @BillingProfileId AND bp.IsDeleted = 0;",
            new
            {
                OrderId = orderId,
                AccountId = accountId,
                BillingProfileId = billingProfile.Id,
                BillingType = billingProfile.BillingType,
                BusinessEntityType = billingProfile.BusinessEntityType,
                RecipientName = !string.IsNullOrWhiteSpace(billingProfile.CompanyName) ? billingProfile.CompanyName : $"{billingProfile.FirstName} {billingProfile.LastName}".Trim(),
                TaxOffice = billingProfile.TaxOffice,
                TaxNumberType = billingProfile.TaxNumberType,
                Email = billingProfile.Email,
                Phone = billingProfile.Phone,
                CountryCode = billingProfile.CountryCode,
                City = billingProfile.City,
                District = billingProfile.District,
                AddressLine1 = billingProfile.AddressLine1,
                AddressLine2 = billingProfile.AddressLine2,
                PostalCode = billingProfile.PostalCode
            }, transaction, cancellationToken: cancellationToken));
    }

    private static async Task<IReadOnlyCollection<CheckoutCartItemDto>> GetCartItemsAsync(DbConnection connection, DbTransaction? transaction, Guid cartId, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<CheckoutCartItemDto>(new CommandDefinition(@"
            SELECT ci.Id, ci.PlanId, ci.PlanCode, p.Name AS PlanName, CAST(NULL AS national character varying(400)) AS Description, ci.BillingInterval, ci.Quantity,
                   COALESCE(pp.Currency, p.Currency, c.Currency, 'TRY') AS Currency,
                   COALESCE(pp.Amount, p.PriceMonthlyDecimal, 0) AS UnitPrice,
                   COALESCE(pp.Amount, p.PriceMonthlyDecimal, 0) AS Subtotal
            FROM dbo.CartItems ci
            INNER JOIN dbo.CheckoutSessions c ON c.Id = ci.CartId
            INNER JOIN dbo.Plans p ON p.Id = ci.PlanId
            LEFT JOIN dbo.PlanPrices pp ON pp.PlanId = p.Id AND pp.IsActive = 1 AND pp.Currency = c.Currency
                  AND pp.BillingPeriod = CASE WHEN ci.BillingInterval = 'yearly' THEN 'Yearly' ELSE 'Monthly' END
            WHERE ci.CartId = @CartId
            ORDER BY ci.Id;",
            new { CartId = cartId }, transaction, cancellationToken: cancellationToken));
        var items = rows.ToArray();
        var planIds = items.Select(item => item.PlanId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        if (planIds.Length == 0)
            return items;

        var featureRows = await connection.QueryAsync<CartFeatureRow>(new CommandDefinition(@"
            SELECT PlanId, FeatureKey, IsEnabled, LimitValue
            FROM dbo.PlanFeatures
            WHERE PlanId IN @PlanIds AND IsEnabled = 1
            ORDER BY FeatureKey;",
            new { PlanIds = planIds }, transaction, cancellationToken: cancellationToken));
        var featuresByPlan = featureRows
            .GroupBy(row => row.PlanId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => new BillingFeatureDto { FeatureKey = row.FeatureKey, IsEnabled = row.IsEnabled, LimitValue = row.LimitValue }).ToArray());

        foreach (var item in items)
        {
            if (!item.PlanId.HasValue || !featuresByPlan.TryGetValue(item.PlanId.Value, out var features))
                continue;
            item.Features = features;
            item.IncludedUsers = features.FirstOrDefault(feature => string.Equals(feature.FeatureKey, "MaxUsers", StringComparison.OrdinalIgnoreCase))?.LimitValue;
        }

        return items;
    }

    private static async Task RollbackIfActiveAsync(DbTransaction transaction, CancellationToken cancellationToken)
    {
        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // The transaction may already be committed or rolled back; preserve the original failure.
        }
    }

    private static async Task<Guid> GetOrCreateCartIdAsync(DbConnection connection, DbTransaction transaction, int accountId, string currency, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        // The cart stays locked while its items are replaced; otherwise PostgreSQL would miss an item added in parallel.
        var existing = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition($@"
            SELECT {d.Top("1")} Id
            FROM dbo.CheckoutSessions
            WHERE AccountId = @AccountId AND Status = 'open' AND ExpiresAt > SYSUTCDATETIME()
            ORDER BY {NewestCartFirst}{d.Limit("1")}{d.ForUpdate()};",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
        if (existing.HasValue)
            return existing.Value;
        var id = Guid.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.CheckoutSessions (Id, AccountId, Currency, Status, ExpiresAt)
            VALUES (@Id, @AccountId, @Currency, 'open', {d.DateAdd("hour", "4", "SYSUTCDATETIME()")});",
            new { Id = id, AccountId = accountId, Currency = currency }, transaction, cancellationToken: cancellationToken));
        return id;
    }

    // One default per account: every change of an account's profiles waits for the one before.
    private static async Task LockProfilesAsync(DbTransaction transaction, int accountId, CancellationToken cancellationToken)
    {
        if (!await transaction.LockAsync($"TaskRite:BillingProfiles:{accountId}", TimeSpan.FromSeconds(10), cancellationToken))
            throw new TimeoutException("The billing profiles are busy.");
    }

    private static async Task ClearDefaultsAsync(DbConnection connection, DbTransaction transaction, int accountId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.BillingProfiles SET IsDefault = 0, UpdatedAt = SYSUTCDATETIME() WHERE AccountId = @AccountId AND IsDeleted = 0;",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
    }

    private static async Task EnsureDefaultIfOnlyProfileAsync(DbConnection connection, DbTransaction transaction, int accountId, long profileId, CancellationToken cancellationToken)
    {
        var anyDefault = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.BillingProfiles WHERE AccountId = @AccountId AND IsDefault = 1 AND IsDeleted = 0) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END;",
            new { AccountId = accountId }, transaction, cancellationToken: cancellationToken));
        if (!anyDefault)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.BillingProfiles SET IsDefault = 1 WHERE AccountId = @AccountId AND Id = @ProfileId;",
                new { AccountId = accountId, ProfileId = profileId }, transaction, cancellationToken: cancellationToken));
        }
    }

    private static object BuildProfileParams(int accountId, BillingProfileRequestDto request, ProtectedTaxIdentifier? protectedTax, long? id = null)
    {
        return new
        {
            Id = id,
            AccountId = accountId,
            ProfileName = request.ProfileName.Trim(),
            BillingType = request.BillingType.Trim().ToLowerInvariant(),
            BusinessEntityType = string.IsNullOrWhiteSpace(request.BusinessEntityType) ? null : request.BusinessEntityType.Trim().ToLowerInvariant(),
            FirstName = NullIfWhiteSpace(request.FirstName),
            LastName = NullIfWhiteSpace(request.LastName),
            CompanyName = NullIfWhiteSpace(request.CompanyName),
            TaxOffice = NullIfWhiteSpace(request.TaxOffice),
            TaxNumberType = protectedTax?.TaxNumberType ?? NullIfWhiteSpace(request.TaxNumberType),
            TaxNumberEncrypted = protectedTax?.Ciphertext,
            TaxNumberNonce = protectedTax?.Nonce,
            TaxNumberAuthTag = protectedTax?.AuthTag,
            TaxNumberLookupHash = protectedTax?.LookupHash,
            TaxNumberLast4 = protectedTax?.Last4,
            EncryptionKeyId = protectedTax?.EncryptionKeyId,
            Email = request.Email.Trim(),
            Phone = NullIfWhiteSpace(request.Phone),
            CountryCode = request.CountryCode.Trim().ToUpperInvariant(),
            City = request.City.Trim(),
            District = NullIfWhiteSpace(request.District),
            AddressLine1 = request.AddressLine1.Trim(),
            AddressLine2 = NullIfWhiteSpace(request.AddressLine2),
            PostalCode = NullIfWhiteSpace(request.PostalCode),
            IsDefault = request.IsDefault == true
        };
    }

    private static BillingProfileDto MaskProfile(BillingProfileDto profile)
    {
        profile.TaxNumberMasked = string.IsNullOrWhiteSpace(profile.TaxNumberLast4) ? null : $"******{profile.TaxNumberLast4}";
        return profile;
    }

    private static PaymentProviderDto ToPaymentProvider(PaymentProviderRow row) => new()
    {
        Code = row.Code,
        DisplayName = row.DisplayName,
        Description = row.Description,
        IsEnabled = row.IsEnabled,
        IsConfigured = row.IsConfigured,
        SupportedCurrencies = SplitCsv(row.SupportedCurrencies),
        SupportedPaymentMethods = SplitCsv(row.SupportedPaymentMethods),
        SortOrder = row.SortOrder
    };

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyCollection<string> SplitCsv(string? value) => string.IsNullOrWhiteSpace(value)
        ? Array.Empty<string>()
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private sealed class CartFeatureRow
    {
        public int PlanId { get; set; }
        public string FeatureKey { get; set; } = string.Empty;
        public bool IsEnabled { get; set; }
        public int? LimitValue { get; set; }
    }

    private sealed class PaymentProviderRow
    {
        public string Code { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? Description { get; set; }
        public bool IsEnabled { get; set; }
        public bool IsConfigured { get; set; }
        public string? SupportedCurrencies { get; set; }
        public string? SupportedPaymentMethods { get; set; }
        public int SortOrder { get; set; }
    }
}
