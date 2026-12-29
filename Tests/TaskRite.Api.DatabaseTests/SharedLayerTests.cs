using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Security.RateLimiting;

namespace TaskRite.Api.DatabaseTests;

/// <summary>What every repository relies on, whichever database it talks to.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class SharedLayerTests(TestDatabase test)
{
    private sealed record Row(int Id, bool Active, string Name, DateTimeOffset At, TimeSpan? Start, DateTime Day);

    [Fact]
    public async Task Values_arrive_in_the_types_the_models_use()
    {
        await using var connection = await test.OpenAsync();
        var at = new DateTimeOffset(2026, 5, 4, 12, 30, 0, TimeSpan.FromHours(3));
        var row = await connection.QuerySingleAsync<Row>("""
            SELECT CAST(COUNT(*) AS int) AS Id, CAST(CASE WHEN @active=1 THEN 1 ELSE 0 END AS bit) AS Active, 'x' AS Name,
              CAST(@at AS datetimeoffset) AS At, CAST(@start AS time(0)) AS Start, CAST(@day AS date) AS Day
            """, new { active = true, at, start = new TimeSpan(8, 15, 0), day = new DateTime(2026, 5, 4) });
        Assert.Equal(new Row(1, true, "x", at, new TimeSpan(8, 15, 0), new DateTime(2026, 5, 4)), row);
    }

    [Fact]
    public async Task Lists_expand_and_an_empty_list_matches_nothing()
    {
        var first = await test.Data.UserAsync();
        var second = await test.Data.UserAsync();
        await using var connection = await test.OpenAsync();
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE ID IN @ids", new { ids = new[] { first, second } }));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE ID IN @ids", new { ids = Array.Empty<int>() }));
        Assert.Equal(
            1,
            await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE ID=@first AND Username NOT IN @names", new { first, names = Array.Empty<string>() }));
    }

    [Fact]
    public async Task Text_ignores_case_in_comparisons_patterns_and_unique_indexes()
    {
        var name = TestData.Unique("Case");
        await test.Data.UserAsync(name);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Username=@name", new { name = name.ToUpperInvariant() }));
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Username LIKE @part", new { part = "%" + name[2..].ToUpperInvariant() + "%" }));
        var error = await Assert.ThrowsAnyAsync<DbException>(() => test.Data.UserAsync(name.ToLowerInvariant()));
        Assert.True(error.IsUniqueViolation());
    }

    [Fact]
    public async Task Date_arithmetic_counts_like_sql_server()
    {
        var dialect = test.Database.Dialect;
        var from = new DateTime(2026, 1, 31, 23, 59, 50);
        var to = new DateTime(2026, 3, 1, 0, 0, 10);
        async Task<int> DiffAsync(string unit)
            => await test.Data.ScalarAsync<int>($"SELECT {dialect.DateDiff(unit, "CAST(@from AS datetime2)", "CAST(@to AS datetime2)")}", new { from, to });
        Assert.Equal(2, await DiffAsync("month"));
        Assert.Equal(29, await DiffAsync("day"));
        Assert.Equal(28 * 1440 + 1, await DiffAsync("minute"));
        Assert.Equal(
            from.AddMinutes(-90),
            await test.Data.ScalarAsync<DateTime>($"SELECT {dialect.DateAdd("minute", "@amount", "CAST(@from AS datetime2)")}", new { from, amount = -90 }));
        var turkey = await test.Data.ScalarAsync<DateTime>("SELECT " + TurkeySqlTime.Now);
        Assert.InRange(turkey - DateTime.UtcNow, TimeSpan.FromHours(3) - TimeSpan.FromMinutes(2), TimeSpan.FromHours(3) + TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task Json_numbers_and_number_checks_work()
    {
        var dialect = test.Database.Dialect;
        await using var connection = await test.OpenAsync();
        Assert.Equal(
            new[] { 3, 5 },
            (await connection.QueryAsync<int>($"SELECT value FROM {dialect.JsonNumbers("@json")} AS numbers ORDER BY value", new { json = "[5,3]" })).ToArray());
        Assert.Equal(42, await connection.ExecuteScalarAsync<int?>($"SELECT {dialect.TryInt("@text")}", new { text = "42" }));
        Assert.Null(await connection.ExecuteScalarAsync<int?>($"SELECT {dialect.TryInt("@text")}", new { text = "forty" }));
    }

    [Fact]
    public async Task Transaction_lock_refuses_a_second_owner_and_leaves_its_transaction_usable()
    {
        var resource = TestData.Unique("lock");
        await using var first = await test.OpenAsync();
        await using var second = await test.OpenAsync();
        await using var owner = await first.BeginLockingTransactionAsync();
        await using var waiter = await second.BeginLockingTransactionAsync();
        Assert.True(await owner.LockAsync(resource, TimeSpan.FromSeconds(1)));
        Assert.False(await waiter.LockAsync(resource, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(1, await second.ExecuteScalarAsync<int>("SELECT 1", transaction: waiter));
        await owner.CommitAsync();
        Assert.True(await waiter.LockAsync(resource, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Shared_locks_tolerate_each_other_but_no_exclusive_one()
    {
        var resource = TestData.Unique("lock");
        await using var first = await test.OpenAsync();
        await using var second = await test.OpenAsync();
        await using var one = await first.BeginTransactionAsync();
        await using var two = await second.BeginTransactionAsync();
        Assert.True(await one.LockSharedAsync(resource, TimeSpan.FromSeconds(1)));
        Assert.True(await two.LockSharedAsync(resource, TimeSpan.FromSeconds(1)));
        Assert.False(await two.LockAsync(resource, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task Session_lock_belongs_to_one_connection_until_it_closes()
    {
        var resource = TestData.Unique("session");
        await using var second = test.Database.CreateDedicatedConnection();
        await second.OpenAsync();
        await using (var first = test.Database.CreateDedicatedConnection())
        {
            await first.OpenAsync();
            Assert.True(await first.TryLockSessionAsync(resource));
            Assert.True(await first.HoldsSessionLockAsync(resource));
            Assert.False(await second.TryLockSessionAsync(resource));
            Assert.False(await second.HoldsSessionLockAsync(resource));
        }
        for (var attempt = 0; attempt < 20 && !await second.TryLockSessionAsync(resource); attempt++)
            await Task.Delay(100);
        Assert.True(await second.HoldsSessionLockAsync(resource));
    }

    [Fact]
    public async Task Rate_limit_counts_every_parallel_request()
    {
        var store = new SqlRateLimitCounterStore(test.Configuration);
        // Many new counters at once: their gaps in the index are next to each other, which must not end in a deadlock.
        for (var round = 0; round < 3; round++)
            Assert.All(await Concurrency.TogetherAsync(60, _ => store.IncrementAsync(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1))),
                counter => Assert.Equal(1, counter.Count));
        var key = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.IncrementAsync(key, now, TimeSpan.FromMinutes(5))));
        Assert.Equal(Enumerable.Range(1, 12), results.Select(result => result.Count).Order());
        Assert.Equal(12, (await store.GetAsync(key, now))!.Count);
        Assert.Equal(1, (await store.IncrementAsync(key, now.AddMinutes(6), TimeSpan.FromMinutes(5))).Count);
        await store.ClearAsync(key);
        Assert.Null(await store.GetAsync(key, now));
    }
}
