using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TaskRite.Api.Infrastructure.Common.Hosting;

public static class DataProtectionRegistration
{
    public static IServiceCollection AddTaskRiteDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var path = configuration["DataProtection:KeyRingPath"];
        // Explicit opt-in: never silently abandon an existing key ring or change its discriminator.
        if (string.IsNullOrWhiteSpace(path))
            return services;

        var keyRing = PrepareKeyRing(path);
        var builder = services.AddDataProtection().PersistKeysToFileSystem(keyRing);
        var applicationName = configuration["DataProtection:ApplicationName"];
        if (!string.IsNullOrWhiteSpace(applicationName))
            builder.SetApplicationName(applicationName);

        var certificatePath = configuration["DataProtection:CertificatePath"];
        if (!string.IsNullOrWhiteSpace(certificatePath))
        {
            var certificate = LoadCertificate(certificatePath, configuration["DataProtection:CertificatePassword"]);
            services.AddSingleton(certificate);
            builder.ProtectKeysWithCertificate(certificate);
        }
        return services;
    }

    private static DirectoryInfo PrepareKeyRing(string path)
    {
        if (!Path.IsPathRooted(path))
            throw new InvalidOperationException("DataProtection:KeyRingPath must be absolute.");
        var root = Path.GetFullPath(path);
        if (root.Replace('\\', '/').Split('/').Contains("wwwroot", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Data Protection keys must not be under a public web root.");
        return Directory.CreateDirectory(root);
    }

    private static X509Certificate2 LoadCertificate(string path, string? password)
    {
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        if (certificate.HasPrivateKey)
            return certificate;
        certificate.Dispose();
        throw new InvalidOperationException("Data Protection certificate requires a private key.");
    }
}
