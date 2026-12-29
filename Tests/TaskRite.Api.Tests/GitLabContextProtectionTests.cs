using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabContextProtectionTests
{
    private const string Origin = "https://gitlab.fixture.test";

    private static GitLabTokenProtector Create(string id = "old", bool previous = false) => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["GitLab:TokenProtection:EncryptionKeyId"] = id,
        ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat(id == "old" ? (byte)1 : (byte)2, 32).ToArray()),
        ["GitLab:TokenProtection:PreviousKeys:old"] = previous ? Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()) : null
    }.Where(x => x.Value != null)).Build());

    [Theory]
    [InlineData(2, 1, "https://gitlab.fixture.test")]
    [InlineData(1, 2, "https://gitlab.fixture.test")]
    [InlineData(1, 1, "https://other.fixture.test")]
    public void Other_scope_rejects_ciphertext(int product, int integration, string origin)
    {
        var p = Create();
        var value = p.Protect("synthetic-token", 1, 1, Origin);
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(value, product, integration, origin, 3));
        Assert.Equal("synthetic-token", p.Unprotect(value, 1, 1, "https://GITLAB.fixture.test:443/", 3));
    }

    [Fact]
    public void Restart_and_future_rotation_support_only_v3()
    {
        var value = Create().Protect("synthetic-token", 1, 1, Origin);
        Assert.Equal("synthetic-token", Create().Unprotect(value, 1, 1, Origin, 3));
        var rotated = Create("new", true);
        Assert.Equal("synthetic-token", rotated.Unprotect(value, 1, 1, Origin, 3));
        var rewritten = rotated.Protect("synthetic-token", 1, 1, Origin);
        Assert.StartsWith("enc:v3:new:", rewritten);
        Assert.Throws<InvalidOperationException>(() => Create("new").Unprotect(value, 1, 1, Origin, 3));
    }
}
