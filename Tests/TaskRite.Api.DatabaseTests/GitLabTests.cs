using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.GitLabIntegrations;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class GitLabTests(TestDatabase test)
{
    private readonly IConfiguration _configuration = test.ConfigurationWith(("GitLab:TokenProtection:EncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    private GitLabConnectionStore Store() => new(_configuration, new GitLabTokenProtector(_configuration), new AnyAddress());

    private static ProductGitIntegrationItemRequest Item(string projectId, string? token = "synthetic-token", int? id = null, string baseUrl = "https://gitlab.example.test/")
        => new()
        {
            Id = id,
            BaseUrl = baseUrl,
            ProjectId = projectId,
            ProjectName = " Project " + projectId,
            PersonalAccessToken = token,
            DefaultBranch = "main"
        };

    private Task<string?> StoredTokenAsync(int id) => test.Data.ScalarAsync<string>("SELECT PersonalAccessToken FROM dbo.Product_Git_Integrations WHERE Id = @id", new { id });

    [Fact]
    public async Task Connections_keep_their_encrypted_token_until_a_new_one_is_given()
    {
        var product = await test.Data.ProductAsync();
        var store = Store();
        await store.SaveProductConfigsAsync(product.Id, [Item("1"), Item("2")]);
        var saved = await store.GetProductConfigsAsync(product.Id);
        Assert.Equal(["2", "1"], saved.Select(config => config.ProjectId));
        Assert.All(saved, config => Assert.True(config.HasToken));
        var id = saved[1].Id;
        Assert.StartsWith("enc:v3:", await StoredTokenAsync(id));
        Assert.Equal(
            ("synthetic-token", "https://gitlab.example.test", "Project 1"),
            await store.GetProductConfigWithTokenAsync(product.Id, id) is { } one ? (one.PersonalAccessToken, one.BaseUrl, one.ProjectName!) : default);
        Assert.Equal("2", (await store.GetProductConfigWithTokenAsync(product.Id))!.ProjectId);

        await store.SaveProductConfigsAsync(product.Id, [Item("9", token: null, id: id)]);
        Assert.Equal(("9", "synthetic-token"), await store.GetProductConfigWithTokenAsync(product.Id, id) is { } kept ? (kept.ProjectId, kept.PersonalAccessToken) : default);
        // Another origin needs a new token, and a failure leaves nothing behind.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveProductConfigsAsync(product.Id, [Item("3"), Item("9", null, id, "https://other.example.test")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveProductConfigsAsync(product.Id, [Item("3"), Item("4", token: null)]));
        Assert.Equal(2, (await store.GetProductConfigsAsync(product.Id)).Count);

        var other = await test.Data.ProductAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveProductConfigsAsync(other.Id, [Item("1", id: id)]));
        await store.DeleteProductConfigAsync(other.Id, id);
        Assert.Equal(2, (await store.GetProductConfigsAsync(product.Id)).Count);
        await store.DeleteProductConfigAsync(product.Id, id);
        Assert.Single(await store.GetProductConfigsAsync(product.Id));
    }

    [Fact]
    public async Task Save_decides_on_the_address_after_a_waiting_change()
    {
        var product = await test.Data.ProductAsync();
        var store = Store();
        await store.SaveProductConfigsAsync(product.Id, [Item("1")]);
        var id = (await store.GetProductConfigsAsync(product.Id))[0].Id;
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("UPDATE dbo.Product_Git_Integrations SET BaseUrl = 'https://moved.example.test' WHERE Id = @id", new { id }, transaction);
        // Without the lock the old address would allow keeping the token of the new one.
        var pending = store.SaveProductConfigsAsync(product.Id, [Item("1", token: null, id: id)]);
        Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(300)));
        await transaction.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Equal("https://moved.example.test", (await store.GetProductConfigsAsync(product.Id))[0].BaseUrl);
    }

    [Fact]
    public async Task Parallel_permission_changes_leave_one_whole_set()
    {
        var product = await test.Data.ProductAsync();
        var user = await test.Data.NewMemberAsync(product.Id);
        await Store().SaveProductConfigsAsync(product.Id, [Item("1")]);
        var permissions = new GitLabPermissionRepository(_configuration);
        var config = Assert.Single(await permissions.GetProductConfigIdsAsync(product.Id));
        Assert.True(await permissions.IsProductMemberAsync(product.Id, user));
        Assert.True(await new GitLabIntegrationAccessRepository(_configuration).HasProductAccessAsync(product.Id, user));
        Assert.False(await permissions.IsProductGitLabAdministratorAsync(product.Id, user));
        Assert.True(await permissions.IsProductGitLabAdministratorAsync(product.Id, product.OwnerUserId));
        Assert.True(await permissions.ConfigBelongsToProductAsync(product.Id, config));

        string[] keys = ["a", "b", "c"];
        foreach (var scope in new int?[] { null, config })
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => permissions.SavePermissionStatesAsync(
                product.Id, user, scope, keys.ToDictionary(key => key, _ => i % 2 == 0 ? "allow" : "deny"), product.OwnerUserId))));
            var saved = scope == null
                ? await permissions.GetProductPermissionStatesAsync(product.Id, user)
                : await permissions.GetRepositoryPermissionStatesAsync(product.Id, user, config);
            Assert.Equal(keys, saved.Keys.Order());
            Assert.Single(saved.Values.Distinct());
        }
        await permissions.SavePermissionStatesAsync(product.Id, user, config, new Dictionary<string, string>(), product.OwnerUserId);
        Assert.Empty(await permissions.GetRepositoryPermissionStatesAsync(product.Id, user, config));
        Assert.Equal(3, (await permissions.GetProductPermissionStatesAsync(product.Id, user)).Count);
    }

    [Fact]
    public async Task Token_backfill_reencrypts_old_keys_and_loses_to_a_concurrent_change()
    {
        var product = await test.Data.ProductAsync();
        await Store().SaveProductConfigsAsync(product.Id, [Item("1"), Item("2")]);
        var rotated = new GitLabTokenProtector(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GitLab:TokenProtection:EncryptionKeyId"] = "v2",
            ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["GitLab:TokenProtection:PreviousKeys:v1"] = _configuration["GitLab:TokenProtection:EncryptionKey"]
        }).Build());
        var store = new SqlGitLabTokenBackfillStore(test.Database);
        var first = (await Store().GetProductConfigsAsync(product.Id)).Min(config => config.Id);
        var page = await store.ReadPageAsync(first - 1, 2, default);
        Assert.Equal(2, page.Count);
        Assert.Equal(8, page[0].TokenRowVersion.Length);
        Assert.Single(await store.ReadPageAsync(first - 1, 1, default));

        // Any change of the row invalidates what was read.
        await test.Data.ExecuteAsync("UPDATE dbo.Product_Git_Integrations SET ProjectName = 'Renamed' WHERE Id = @first", new { first });
        var ciphertext = rotated.Protect("synthetic-token", product.Id, first, page[0].BaseUrl);
        Assert.False(await store.CompareExchangeAsync(page[0], ciphertext, default));
        var current = (await store.ReadPageAsync(first - 1, 1, default))[0];
        Assert.True(await store.CompareExchangeAsync(current, ciphertext, default));
        Assert.Equal(ciphertext, await StoredTokenAsync(first));
    }

    private sealed class AnyAddress : IGitLabEgressPolicy
    {
        public OutboundEgressOptions NetworkOptions => new();

        public Task<OutboundUrlValidationResult> ValidateAsync(string? url, bool baseUrl = false, CancellationToken cancellationToken = default)
            => Task.FromResult(OutboundUrlValidationResult.Allowed(new Uri(url!), []));
    }
}
