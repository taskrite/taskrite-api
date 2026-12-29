using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Infrastructure.Common.Hosting;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DataProtectionRestoreTests
{
    [Fact]
    public void Backup_restores_old_plaintext_and_new_encrypted_keys_without_rewriting_old_key_material()
    {
        var root = Path.Combine(Path.GetTempPath(), "taskrite-dp-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var original = Path.Combine(root, "original");
            Directory.CreateDirectory(original);
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=TaskRite synthetic restore", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
            var certPath = Path.Combine(root, "test-only.pfx");
            File.WriteAllBytes(certPath, certificate.Export(X509ContentType.Pfx, "test-only"));
            ServiceProvider Provider(string path, bool encrypted)
            {
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DataProtection:KeyRingPath"] = path,
                    ["DataProtection:ApplicationName"] = "restore-contract",
                    ["DataProtection:CertificatePath"] = encrypted ? certPath : null,
                    ["DataProtection:CertificatePassword"] = "test-only"
                }).Build();
                var services = new ServiceCollection().AddLogging();
                services.AddTaskRiteDataProtection(config);
                return services.BuildServiceProvider();
            }
            string oldPayload;
            using (var legacy = Provider(original, false))
            {
                legacy.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(30));
                oldPayload = legacy.GetRequiredService<IDataProtectionProvider>().CreateProtector("restore-purpose").Protect("old synthetic data");
            }
            var oldKey = Directory.GetFiles(original, "*.xml").Single();
            var oldHash = SHA256.HashData(File.ReadAllBytes(oldKey));
            using (var setup = Provider(original, true))
                setup.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow.AddDays(30));
            string newPayload;
            using (var upgraded = Provider(original, true))
            {
                var protector = upgraded.GetRequiredService<IDataProtectionProvider>().CreateProtector("restore-purpose");
                Assert.Equal("old synthetic data", protector.Unprotect(oldPayload));
                newPayload = protector.Protect("new synthetic data");
            }
            Assert.Equal(oldHash, SHA256.HashData(File.ReadAllBytes(oldKey)));
            var backup = Path.Combine(root, "backup");
            var restored = Path.Combine(root, "restored");
            Directory.CreateDirectory(backup);
            Directory.CreateDirectory(restored);
            foreach (var file in Directory.GetFiles(original, "*.xml"))
            {
                var copy = Path.Combine(backup, Path.GetFileName(file));
                File.Copy(file, copy, false);
                Assert.Equal(SHA256.HashData(File.ReadAllBytes(file)), SHA256.HashData(File.ReadAllBytes(copy)));
                File.Copy(copy, Path.Combine(restored, Path.GetFileName(file)), false);
            }
            using (var restore = Provider(restored, true))
            {
                var protector = restore.GetRequiredService<IDataProtectionProvider>().CreateProtector("restore-purpose");
                Assert.Equal("old synthetic data", protector.Unprotect(oldPayload));
                Assert.Equal("new synthetic data", protector.Unprotect(newPayload));
            }
            using (var withoutCertificate = Provider(restored, false))
                Assert.Throws<CryptographicException>(() => withoutCertificate.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector("restore-purpose")
                    .Unprotect(newPayload));
        }
        finally
        {
            Directory.Delete(root, true);
        } // Only this random, test-owned directory.
    }
}
