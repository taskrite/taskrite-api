using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabTokenProtectorTests
{
    private const string Origin = "https://gitlab.fixture.test";

    private static GitLabTokenProtector Create() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["GitLab:TokenProtection:EncryptionKeyId"] = "test-v1",
        ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray())
    }).Build());

    [Fact]
    public void Protect_produces_only_record_bound_v3_and_random_nonce()
    {
        var p = Create();
        var a = p.Protect("synthetic-token", 1, 1, Origin);
        var b = p.Protect("synthetic-token", 1, 1, Origin);
        Assert.StartsWith("enc:v3:test-v1:", a);
        Assert.NotEqual(a, b);
        Assert.DoesNotContain("synthetic-token", a);
        Assert.Equal("synthetic-token", p.Unprotect(a, 1, 1, Origin, 3));
    }

    [Theory]
    [InlineData("synthetic-plaintext")]
    [InlineData("")]
    [InlineData("enc:v1:key:anything")]
    [InlineData("enc:v2:key:anything")]
    [InlineData("enc:v99:key:anything")]
    public void Old_or_plaintext_formats_are_always_rejected(string value)
    {
        Assert.False(Create().IsProtected(value));
        Assert.Throws<InvalidOperationException>(() => Create().Unprotect(value, 1, 1, Origin, 3));
        Assert.Throws<InvalidOperationException>(() => Create().Unprotect(value, 1, 1, Origin, null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_new_token_is_rejected(string value) => Assert.Throws<ArgumentException>(() => Create().Protect(value, 1, 1, Origin));

    [Fact]
    public void Malformed_v3_envelope_is_rejected()
        => Assert.Throws<InvalidOperationException>(() => Create().Unprotect("enc:v3:bad", 1, 1, Origin, 3));

    [Fact]
    public void Tampered_token_is_rejected()
    {
        var p = Create();
        var parts = p.Protect("synthetic-token", 1, 1, Origin).Split(':');
        var bytes = Convert.FromBase64String(parts[4]);
        bytes[0] ^= 1;
        parts[4] = Convert.ToBase64String(bytes);
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(string.Join(':', parts), 1, 1, Origin, 3));
    }

    [Fact]
    public void Token_encrypted_in_the_documented_v3_format_can_be_read()
    {
        var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var nonce = new byte[12];
        var plaintext = Encoding.UTF8.GetBytes("synthetic-token");
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var record = "TaskRite.GitLabPersonalAccessToken|v3|key:test-v1|product:12|origin:https://gitlab.fixture.test:443|integration:34";
        using (var aes = new AesGcm(key, tag.Length))
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Encoding.UTF8.GetBytes(record));
        var stored = $"enc:v3:test-v1:{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(ciphertext)}:{Convert.ToBase64String(tag)}";

        Assert.Equal("synthetic-token", Create().Unprotect(stored, 12, 34, "HTTPS://GitLab.fixture.test/path", 3));
        Assert.ThrowsAny<CryptographicException>(() => Create().Unprotect(stored, 12, 35, Origin, 3));
    }
}
