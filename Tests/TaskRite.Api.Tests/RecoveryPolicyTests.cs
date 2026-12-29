using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.ForgotPassword;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class RecoveryPolicyTests
{
    private static IConfiguration Config(Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Auth:RecoverySecrets:ActiveKeyId"] = "synthetic",
            ["Auth:RecoverySecrets:Keys:synthetic"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("synthetic recovery key 1"))),
            ["Auth:RecoverySecrets:Keys:next"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("synthetic recovery key 2")))
        };
        if (extra != null)
            foreach (var x in extra)
                values[x.Key] = x.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void Purpose_user_email_and_secret_are_bound_and_key_rotation_requires_retained_key()
    {
        var p = new RecoverySecretFingerprintPolicy(Config());
        var original = p.ForWrite("recovery-code", 7, "a@example.invalid", "813429");
        Assert.Equal(original, p.ForWrite("recovery-code", 7, " A@EXAMPLE.INVALID ", "813429"));
        Assert.NotEqual(original, p.ForWrite("password-reset", 7, "a@example.invalid", "813429"));
        Assert.NotEqual(original, p.ForWrite("recovery-code", 8, "a@example.invalid", "813429"));
        Assert.NotEqual(original, p.ForWrite("recovery-code", 7, "b@example.invalid", "813429"));
        Assert.NotEqual(original, p.ForWrite("recovery-code", 7, "a@example.invalid", "813428"));
        var rotated = new RecoverySecretFingerprintPolicy(Config(new() { ["Auth:RecoverySecrets:ActiveKeyId"] = "next" }));
        Assert.Contains(original, rotated.ForLookup("recovery-code", 7, "a@example.invalid", "813429"));
        Assert.NotEqual(original, rotated.ForWrite("recovery-code", 7, "a@example.invalid", "813429"));
        var retired = new RecoverySecretFingerprintPolicy(Config(new() { ["Auth:RecoverySecrets:ActiveKeyId"] = "next", ["Auth:RecoverySecrets:Keys:synthetic"] = null }));
        Assert.DoesNotContain(original, retired.ForLookup("recovery-code", 7, "a@example.invalid", "813429"));
    }

    [Fact]
    public void Missing_or_placeholder_key_fails_closed_without_fallback()
    {
        Assert.Throws<InvalidOperationException>(() => new RecoverySecretFingerprintPolicy(new ConfigurationBuilder().Build()));
        Assert.Throws<InvalidOperationException>(() => new RecoverySecretFingerprintPolicy(Config(new()
        {
            ["Auth:RecoverySecrets:Keys:synthetic"] = Convert.ToBase64String(new byte[32])
        })));
        Assert.Throws<InvalidOperationException>(() => RecoverySecretFingerprintPolicy.RequireDeploymentKeySources(Config()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plaintext_is_default_closed_and_explicit_deadline_is_not_a_sliding_window(bool future)
    {
        Assert.False(new RecoverySecretFingerprintPolicy(Config()).AllowLegacyNow);
        var deadline = future ? DateTimeOffset.UtcNow.AddHours(25) : DateTimeOffset.UtcNow.AddMinutes(-1);
        var c = Config(new() { ["Auth:RecoverySecrets:AllowLegacyPlaintext"] = "true", ["Auth:RecoverySecrets:LegacyReadUntilUtc"] = deadline.ToString("O") });
        if (future)
            Assert.Throws<InvalidOperationException>(() => new RecoverySecretFingerprintPolicy(c));
        else
            Assert.False(new RecoverySecretFingerprintPolicy(c).AllowLegacyNow);
    }
}
