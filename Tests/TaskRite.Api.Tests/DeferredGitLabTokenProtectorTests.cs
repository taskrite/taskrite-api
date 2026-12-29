using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DeferredGitLabTokenProtectorTests
{
    private const string Origin = "https://gitlab.fixture.test";

    private static IConfiguration Config(string? key) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["GitLab:TokenProtection:EncryptionKeyId"] = "v1",
        ["GitLab:TokenProtection:EncryptionKey"] = key,
    }).Build();

    [Fact]
    public void Invalid_key_does_not_break_construction_but_still_blocks_every_credential_operation()
    {
        var protector = new DeferredGitLabTokenProtector(Config("too-short-not-base64"));
        Assert.False(protector.IsProtected(null));
        Assert.True(protector.IsProtected("enc:v3:v1:abc"));
        Assert.Throws<InvalidOperationException>(() => protector.Protect("token", 10, 1, Origin));
        Assert.Throws<InvalidOperationException>(() => protector.Unprotect("enc:v3:v1:abc", 10, 1, Origin, 3));
        Assert.Throws<InvalidOperationException>(() => protector.IsCurrent("enc:v3:v1:abc"));
    }

    [Fact]
    public void Valid_key_round_trips_like_the_strict_protector()
    {
        var key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var deferred = new DeferredGitLabTokenProtector(Config(key));
        var stored = deferred.Protect("synthetic-token", 10, 1, Origin);
        Assert.True(deferred.IsCurrent(stored));
        Assert.Equal("synthetic-token", new GitLabTokenProtector(Config(key)).Unprotect(stored, 10, 1, Origin, 3));
    }
}
