using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Infrastructure.Common.Hosting;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DataProtectionPersistenceTests
{
    [Fact]
    public void Encrypted_key_ring_survives_service_provider_recreation_and_isolates_application_names()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "taskrite-keys-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=TaskRite isolated test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var certificatePath = Path.Combine(temporary, "test.pfx");
            File.WriteAllBytes(certificatePath, certificate.Export(X509ContentType.Pfx, "test-only"));
            ServiceProvider Provider(string name)
            {
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DataProtection:KeyRingPath"] = Path.Combine(temporary, "ring"),
                    ["DataProtection:ApplicationName"] = name,
                    ["DataProtection:CertificatePath"] = certificatePath,
                    ["DataProtection:CertificatePassword"] = "test-only"
                }).Build();
                var services = new ServiceCollection().AddLogging();
                services.AddTaskRiteDataProtection(config);
                return services.BuildServiceProvider();
            }
            string protectedPayload;
            using (var first = Provider("TaskRite-test"))
                protectedPayload = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("test-purpose").Protect("synthetic payload");
            using (var nextRelease = Provider("TaskRite-test"))
                Assert.Equal("synthetic payload", nextRelease.GetRequiredService<IDataProtectionProvider>().CreateProtector("test-purpose").Unprotect(protectedPayload));
            using (var other = Provider("different-app"))
                Assert.Throws<CryptographicException>(() => other.GetRequiredService<IDataProtectionProvider>().CreateProtector("test-purpose").Unprotect(protectedPayload));
            var xml = File.ReadAllText(Directory.GetFiles(Path.Combine(temporary, "ring"), "*.xml").Single());
            Assert.Contains("encryptedSecret", xml);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        } // Test-owned random directory only.
    }

    [Theory]
    [InlineData("relative/keys")]
    [InlineData("C:/test/wwwroot/keys")]
    public void Unsafe_key_paths_are_rejected(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataProtection:KeyRingPath"] = value }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTaskRiteDataProtection(configuration));
    }
}
