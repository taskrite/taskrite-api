using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabTokenMigrationTests
{
    private const string Secret = "synthetic-migration-token";
    private const string Origin = "https://gitlab.fixture.test";

    private static GitLabTokenProtector Create(byte key = 1, string id = "old", bool previous = false)
    {
        var values = new Dictionary<string, string?>
        {
            ["GitLab:TokenProtection:EncryptionKeyId"] = id,
            ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat(key, 32).ToArray())
        };
        if (previous)
            values["GitLab:TokenProtection:PreviousKeys:old"] = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray());
        return new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    private static ProductGitIntegrationRecord Row(int id = 1) => new()
    {
        Id = id,
        ProductId = 10,
        BaseUrl = Origin,
        PersonalAccessToken = Create().Protect(Secret, 10, id, Origin),
        TokenProtectionVersion = 3,
        TokenRowVersion = new byte[] { 1 }
    };

    [Fact]
    public void V3_roundtrip_random_nonce_restart_and_wrong_scope()
    {
        var p = Create();
        var value = p.Protect(Secret, 10, 1, Origin);
        Assert.StartsWith("enc:v3:old:", value);
        Assert.DoesNotContain(Secret, value);
        Assert.NotEqual(value, p.Protect(Secret, 10, 1, Origin));
        Assert.Equal(Secret, Create().Unprotect(value, 10, 1, Origin, 3));
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(value, 11, 1, Origin, 3));
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(value, 10, 2, Origin, 3));
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(value, 10, 1, "https://other.fixture.test", 3));
        Assert.Throws<InvalidOperationException>(() => p.Unprotect(value, 10, 1, Origin, null));
    }

    [Fact]
    public void Wrong_key_and_tamper_reject_without_secret_in_error()
    {
        var p = Create();
        var value = p.Protect(Secret, 10, 1, Origin);
        var wrong = Assert.ThrowsAny<CryptographicException>(() => Create(2).Unprotect(value, 10, 1, Origin, 3));
        Assert.DoesNotContain(Secret, wrong.ToString());
        var parts = value.Split(':');
        var bytes = Convert.FromBase64String(parts[4]);
        bytes[0] ^= 1;
        parts[4] = Convert.ToBase64String(bytes);
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(string.Join(':', parts), 10, 1, Origin, 3));
    }

    [Theory]
    [InlineData(null, "enc:v99:bad")]
    [InlineData(3, Secret)]
    [InlineData(3, "")]
    [InlineData(2, Secret)]
    public void Metadata_and_unknown_formats_never_fall_back(int? version, string value)
        => Assert.Throws<InvalidOperationException>(() => Create().Unprotect(value, 10, 1, Origin, (byte?)version));

    [Fact]
    public void V3_cannot_be_downgraded_by_clearing_metadata()
    {
        var value = Create().Protect(Secret, 10, 1, Origin);
        Assert.Throws<InvalidOperationException>(() => Create().Unprotect(value, 10, 1, Origin, null));
    }

    [Fact]
    public async Task Rotates_v3_records_and_repeat_is_idempotent()
    {
        var p = Create(2, "new", true);
        var store = new MemoryStore(Row(), Row(2), Row(3));
        var runner = new GitLabTokenBackfill(p, store);
        var dry = await runner.RunAsync(false, 1);
        Assert.Equal(3, dry.Pending);
        Assert.False(dry.Complete);
        Assert.Equal(0, store.Writes);
        var result = await runner.RunAsync(true, 1);
        Assert.Equal(3, result.Updated);
        Assert.True(result.Complete);
        foreach (var row in store.Rows)
        {
            Assert.Equal((byte)3, row.TokenProtectionVersion);
            Assert.DoesNotContain(Secret, row.PersonalAccessToken);
            Assert.Equal(Secret, p.Unprotect(row.PersonalAccessToken, row.ProductId, row.Id, row.BaseUrl, row.TokenProtectionVersion));
        }
        var again = await runner.RunAsync(true);
        Assert.Equal(3, again.Current);
        Assert.Equal(0, again.Updated);
        Assert.Equal(3, store.Writes);
    }

    [Fact]
    public async Task Rotation_authenticates_old_key_then_rewrites_to_current_and_legacy_can_close()
    {
        var row = Row();
        row.PersonalAccessToken = Create().Protect(Secret, 10, 1, Origin);
        row.TokenProtectionVersion = 3;
        var store = new MemoryStore(row);
        var rotated = Create(2, "new", true);
        Assert.Equal(Secret, rotated.Unprotect(row.PersonalAccessToken, 10, 1, Origin, 3));
        Assert.Equal(1, (await new GitLabTokenBackfill(rotated, store).RunAsync(true)).Updated);
        Assert.StartsWith("enc:v3:new:", row.PersonalAccessToken);
        Assert.Equal(Secret, Create(2, "new").Unprotect(row.PersonalAccessToken, 10, 1, Origin, 3));
        Assert.Throws<InvalidOperationException>(() => Create(2, "new").Unprotect(Secret, 10, 1, Origin, null));
    }

    [Fact]
    public async Task Concurrent_replacement_or_delete_is_not_overwritten()
    {
        var store = new MemoryStore(Row()) { Conflict = true };
        var result = await new GitLabTokenBackfill(Create(2, "new", true), store).RunAsync(true);
        Assert.Equal(1, result.Conflicts);
        Assert.False(result.Complete);
        Assert.Equal(0, store.Writes);
        Assert.Equal(Secret, Create().Unprotect(store.Rows[0].PersonalAccessToken, 10, 1, Origin, 3));
    }

    [Fact]
    public async Task Record_failure_isolated_and_rerun_continues_without_rewriting_success()
    {
        var first = Row();
        first.PersonalAccessToken = "enc:corrupt";
        var store = new MemoryStore(first, Row(2));
        var runner = new GitLabTokenBackfill(Create(2, "new", true), store);
        var partial = await runner.RunAsync(true);
        Assert.Equal(1, partial.Failed);
        Assert.Equal(1, partial.Updated);
        Assert.False(partial.Complete);
        first.PersonalAccessToken = Create().Protect(Secret, 10, 1, Origin);
        var resumed = await runner.RunAsync(true);
        Assert.Equal(1, resumed.Updated);
        Assert.Equal(1, resumed.Current);
        Assert.True(resumed.Complete);
    }

    [Fact]
    public async Task Unavailable_store_and_cancellation_fail_closed()
    {
        var store = new MemoryStore(Row()) { Unavailable = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitLabTokenBackfill(Create(2, "new", true), store).RunAsync(true));
        Assert.Equal(0, store.Writes);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GitLabTokenBackfill(Create(2, "new", true), new MemoryStore(Row()))
            .RunAsync(true, ct: new CancellationToken(true)));
    }

    [Fact]
    public void Missing_key_fails_closed_and_internal_record_cannot_serialize_credentials()
    {
        Assert.Throws<InvalidOperationException>(() => new GitLabTokenProtector(new ConfigurationBuilder().Build()));
        var row = Row();
        row.PersonalAccessToken = Create().Protect(Secret, 10, 1, Origin);
        row.TokenProtectionVersion = 3;
        var json = JsonSerializer.Serialize(row);
        Assert.DoesNotContain(Secret, json);
        Assert.DoesNotContain("enc:", json);
        Assert.DoesNotContain("TokenProtectionVersion", json);
        Assert.DoesNotContain("TokenRowVersion", json);
        row.PersonalAccessToken = Secret;
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(row));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("********")]
    [InlineData("••••••")]
    [InlineData("[REDACTED]")]
    [InlineData("[UNCHANGED]")]
    public void Blank_masks_and_explicit_placeholders_preserve_token(string? value) => Assert.True(GitLabTokenInput.IsUnchanged(value));

    [Theory]
    [InlineData("synthetic-new-token")]
    [InlineData("enc:v2:untrusted-caller-value")]
    public void Actual_supplied_token_is_not_treated_as_stored_ciphertext(string value) => Assert.False(GitLabTokenInput.IsUnchanged(value));

    private sealed class MemoryStore(params ProductGitIntegrationRecord[] rows) : IGitLabTokenBackfillStore
    {
        public List<ProductGitIntegrationRecord> Rows { get; } = rows.ToList();
        public bool Conflict { get; init; }
        public bool Unavailable { get; init; }
        public int Writes { get; private set; }

        public Task<IReadOnlyList<ProductGitIntegrationRecord>> ReadPageAsync(int afterId, int size, CancellationToken ct)
        {
            if (Unavailable)
                throw new InvalidOperationException("synthetic store unavailable");
            return Task.FromResult<IReadOnlyList<ProductGitIntegrationRecord>>(Rows.Where(r => r.Id > afterId).OrderBy(r => r.Id).Take(size).ToList());
        }

        public Task<bool> CompareExchangeAsync(ProductGitIntegrationRecord original, string value, CancellationToken ct)
        {
            if (Conflict)
                return Task.FromResult(false);
            original.PersonalAccessToken = value;
            original.TokenProtectionVersion = 3;
            Writes++;
            return Task.FromResult(true);
        }
    }
}
