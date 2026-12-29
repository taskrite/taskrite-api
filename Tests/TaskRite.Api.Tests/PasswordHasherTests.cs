using System.Security.Cryptography;
using System.Text;
using TaskRite.Api.Application.Security;
using Xunit;

public sealed class PasswordHasherTests
{
    [Fact]
    public void PasswordHasher_Verifies_LegacySha256_AndRequestsRehash()
    {
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("secret"))).ToLowerInvariant();

        var valid = PasswordHasher.VerifyPassword("secret", legacyHash, out var needsRehash);

        Assert.True(valid);
        Assert.True(needsRehash);
    }

    [Fact]
    public void PasswordHasher_Verifies_Pbkdf2_WithoutLegacyRehash()
    {
        var hash = PasswordHasher.HashPassword("correct horse battery staple");

        var valid = PasswordHasher.VerifyPassword("correct horse battery staple", hash, out var needsRehash);

        Assert.True(valid);
        Assert.False(needsRehash);
        Assert.StartsWith("PBKDF2-SHA256$", hash);
    }
}
