using System.Data.Common;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Checkout.Models;
using TaskRite.Api.Infrastructure.Checkout;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class CheckoutTests(TestDatabase test)
{
    private readonly CheckoutRepository _checkout = new(test.Configuration);

    [Fact]
    public async Task Cart_becomes_an_order_with_a_copy_of_the_invoice_details()
    {
        var product = await test.Data.ProductAsync();
        var account = product.AccountId;
        Assert.Equal(account, await _checkout.GetAccountIdForUserAsync(product.OwnerUserId));
        Assert.True(await _checkout.IsAccountBillingAdminAsync(account, product.OwnerUserId));
        Assert.Equal("TRY", await _checkout.GetAccountBillingCurrencyAsync(account));
        Assert.Null(await _checkout.GetOpenCartAsync(account));

        var plan = (await _checkout.GetPlanByCodeAsync("premium", "USD"))!;
        var cart = await _checkout.UpsertCartItemAsync(account, plan, "monthly", 1);
        Assert.InRange(cart.ExpiresAt!.Value - DateTime.UtcNow, TimeSpan.FromMinutes(238), TimeSpan.FromMinutes(242));
        var item = Assert.Single(cart.Items);
        Assert.Equal((2, "premium", "Premium", "USD", 5m, 15), (item.PlanId, item.PlanCode, item.PlanName, item.Currency, item.UnitPrice, item.IncludedUsers));

        item = Assert.Single((await _checkout.UpdateCartItemAsync(account, item.Id, null, 3))!.Items);
        Assert.Equal(("monthly", 3), (item.BillingInterval, item.Quantity));
        // There is no yearly price, so the plan's own monthly one is shown.
        item = Assert.Single((await _checkout.UpdateCartItemAsync(account, item.Id, "yearly", null))!.Items);
        Assert.Equal(("yearly", 3, 199m), (item.BillingInterval, item.Quantity, item.UnitPrice));
        var stranger = await test.Data.ProductAsync();
        await _checkout.UpdateCartItemAsync(stranger.AccountId, item.Id, null, 9);
        await _checkout.DeleteCartItemAsync(stranger.AccountId, item.Id);
        Assert.Equal(3, Assert.Single((await _checkout.GetOpenCartAsync(account))!.Items).Quantity);

        var tax = new ProtectedTaxIdentifier([1, 2], [3], [4], [5, 6], "8901", "tckn", "key-1");
        var profile = await _checkout.CreateBillingProfileAsync(account, Profile("Home"), tax);
        var quote = new CheckoutQuoteDto
        {
            Currency = "USD",
            Subtotal = 15,
            TaxTotal = 3,
            GrandTotal = 18,
            Lines = [new CheckoutQuoteLineDto { PlanId = 2, PlanCode = "premium", Label = "Premium", Quantity = 3, UnitPrice = 5, Subtotal = 15, TaxTotal = 3, Total = 18 }]
        };
        var key = TestData.Unique("key");
        var order = (await _checkout.CreateOrderAsync(account, cart, quote, profile, "manual_pending", key))!;
        var stored = (await _checkout.GetOrderByIdempotencyKeyAsync(account, key))!;
        Assert.Equal((order.Id, order.OrderNumber, "pending_payment", "USD", 18m), (stored.Id, stored.OrderNumber, stored.Status, stored.Currency, stored.GrandTotal));
        Assert.Null(await _checkout.GetOpenCartAsync(account));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.OrderItems WHERE OrderId = @Id AND Total = 18", new { order.Id }));
        Assert.Equal([1, 2], await test.Data.ScalarAsync<byte[]>("""
            SELECT TaxNumberEncrypted
            FROM dbo.OrderBillingSnapshots
            WHERE OrderId = @Id AND RecipientName = 'Ada Lovelace'
            """, new { order.Id }));
    }

    [Fact]
    public async Task Parallel_plan_choices_leave_one_item_in_the_cart()
    {
        var product = await test.Data.ProductAsync();
        var plan = (await _checkout.GetPlanByCodeAsync("premium"))!;
        var cart = await _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", 1);
        await Concurrency.TogetherAsync(8, index => _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", index + 1));
        var item = Assert.Single((await _checkout.GetOpenCartAsync(product.AccountId))!.Items);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.CartItems WHERE CartId = @Id", new { cart.Id }));
        Assert.Empty((await _checkout.DeleteCartItemAsync(product.AccountId, item.Id))!.Items);
    }

    [Fact]
    public async Task Changing_an_item_while_choosing_a_plan_ends_without_a_deadlock()
    {
        var product = await test.Data.ProductAsync();
        var plan = (await _checkout.GetPlanByCodeAsync("premium"))!;
        var cart = await _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", 1);
        for (var round = 0; round < 40; round++)
        {
            var item = Assert.Single(cart.Items);
            var change = _checkout.UpdateCartItemAsync(product.AccountId, item.Id, "yearly", 2);
            try
            {
                cart = await _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", 1);
                await change;
            }
            catch (DbException error) when (!test.IsPostgreSql && error.IsDeadlock())
            {
                cart = (await _checkout.GetOpenCartAsync(product.AccountId))!;
            }
        }
    }

    [Fact]
    public async Task An_account_always_has_one_default_billing_profile()
    {
        var account = (await test.Data.ProductAsync()).AccountId;
        var first = await _checkout.CreateBillingProfileAsync(account, Profile("First"), null);
        Assert.True(first.IsDefault);
        Assert.Null(first.TaxNumberMasked);
        var second = await _checkout.CreateBillingProfileAsync(account, Profile("Second", isDefault: true), null);
        Assert.Equal([second.Id, first.Id], (await _checkout.GetBillingProfilesAsync(account)).Select(profile => profile.Id));

        var tax = new ProtectedTaxIdentifier([1], [2], [3], [4], "4321", "tckn", "key-1");
        var updated = (await _checkout.UpdateBillingProfileAsync(account, first.Id, Profile("Renamed", isDefault: true), tax, replaceTaxNumber: true))!;
        Assert.Equal(("Renamed", true, "******4321", "tckn"), (updated.ProfileName, updated.IsDefault, updated.TaxNumberMasked, updated.TaxNumberType));
        updated = (await _checkout.UpdateBillingProfileAsync(account, first.Id, Profile("Again"), null, replaceTaxNumber: false))!;
        Assert.Equal(("Again", true, "4321"), (updated.ProfileName, updated.IsDefault, updated.TaxNumberLast4));
        Assert.Null(await _checkout.UpdateBillingProfileAsync(account, 0, Profile("Nobody"), null, false));

        Assert.True(await _checkout.SetDefaultBillingProfileAsync(account, second.Id));
        Assert.False(await _checkout.SetDefaultBillingProfileAsync(account, 0));
        Assert.True(await _checkout.DeleteBillingProfileAsync(account, second.Id));
        Assert.Null(await _checkout.GetBillingProfileAsync(account, second.Id));
        Assert.True((await _checkout.GetBillingProfileAsync(account, first.Id))!.IsDefault);

        await Task.WhenAll(Enumerable.Range(0, 8).Select<int, Task>(index => index % 2 == 0
            ? _checkout.CreateBillingProfileAsync(account, Profile("P" + index, isDefault: true), null)
            : _checkout.SetDefaultBillingProfileAsync(account, first.Id)));
        var profiles = await _checkout.GetBillingProfilesAsync(account);
        Assert.Equal(5, profiles.Count);
        Assert.Single(profiles, profile => profile.IsDefault);
    }

    [Fact]
    public async Task Parallel_first_choices_open_one_cart()
    {
        var product = await test.Data.ProductAsync();
        var plan = (await _checkout.GetPlanByCodeAsync("premium"))!;
        await Concurrency.TogetherAsync(8, _ => _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", 1));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.CheckoutSessions WHERE AccountId = @AccountId", new { product.AccountId }));
    }

    [Fact]
    public async Task A_cart_is_ordered_once()
    {
        var product = await test.Data.ProductAsync();
        var plan = (await _checkout.GetPlanByCodeAsync("premium"))!;
        var cart = await _checkout.UpsertCartItemAsync(product.AccountId, plan, "monthly", 1);
        var profile = await _checkout.CreateBillingProfileAsync(product.AccountId, Profile("Home"), null);
        var quote = new CheckoutQuoteDto
        {
            Currency = "TRY",
            GrandTotal = 18,
            Lines = [new CheckoutQuoteLineDto { PlanId = 2, PlanCode = "premium", Label = "Premium", Quantity = 1, Total = 18 }]
        };
        var orders = await Concurrency.TogetherAsync(
            6,
            index => _checkout.CreateOrderAsync(product.AccountId, cart, quote, profile, "manual_pending", TestData.Unique("key" + index)));
        Assert.Single(orders, order => order != null);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Orders WHERE CartId = @Id", new { cart.Id }));
    }

    [Fact]
    public async Task Deleting_an_unknown_billing_profile_is_reported()
    {
        var account = (await test.Data.ProductAsync()).AccountId;
        var profile = await _checkout.CreateBillingProfileAsync(account, Profile("Only"), null);
        await test.Data.ExecuteAsync("UPDATE dbo.BillingProfiles SET IsDefault = 0 WHERE Id = @Id", new { profile.Id });
        Assert.False(await _checkout.DeleteBillingProfileAsync(account, 0));
        Assert.True(await _checkout.DeleteBillingProfileAsync(account, profile.Id));
    }

    [Fact]
    public async Task Payment_providers_are_listed_with_their_currencies()
    {
        Assert.Contains(await _checkout.GetPaymentProvidersAsync(), provider => provider.Code == "manual_pending");
        var manual = (await _checkout.GetPaymentProviderAsync("MANUAL_PENDING"))!;
        Assert.Equal((false, 1000), (manual.IsEnabled, manual.SortOrder));
        Assert.Equal(["USD", "TRY"], manual.SupportedCurrencies);
        Assert.Null(await _checkout.GetPaymentProviderAsync("missing"));
    }

    private static BillingProfileRequestDto Profile(string name, bool? isDefault = null) => new()
    {
        ProfileName = name,
        FirstName = "Ada",
        LastName = "Lovelace",
        Email = "ada@example.test",
        City = "İstanbul",
        AddressLine1 = "Street 1",
        IsDefault = isDefault
    };
}
