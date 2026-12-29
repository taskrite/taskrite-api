using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabRecordProtectionRegressionTests
{
    private static GitLabTokenProtector Create() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()),
        // Stale deployment settings must never re-enable plaintext reads.
        ["GitLab:TokenProtection:AllowLegacyPlaintext"] = "true"
    }).Build());

    [Fact]
    public void Same_product_different_integration_rejects_ciphertext_transplant()
    {
        var p = Create();
        var value = p.Protect("synthetic-secret", 1, 10, "https://gitlab.fixture.test");
        Assert.ThrowsAny<Exception>(() => p.Unprotect(value, 1, 11, "https://gitlab.fixture.test", 3));
    }

    [Fact]
    public void Plaintext_is_rejected_even_if_obsolete_flag_is_true()
        => Assert.Throws<InvalidOperationException>(() => Create().Unprotect("synthetic-legacy", 1, 10, "https://gitlab.fixture.test", null));
}
